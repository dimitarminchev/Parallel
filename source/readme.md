# Source

Source code for **Parallel**. There are four projects. They all target **.NET 10**, and all of them use `Parallel.Shared`.

```
source/
├── Parallel.Shared/   Class library: wire protocol and networking primitives
├── Parallel.Server/   Console TCP conference server (Windows, Linux, macOS)
├── Parallel.Client/   .NET MAUI client app for Windows and Android
└── Parallel.Client.Linux/   Avalonia client app for Ubuntu Linux (reuses Parallel.Client's shared code)
```

| Project | Type | Target framework | References |
|---|---|---|---|
| `Parallel.Shared` | Class library | `net10.0` | none |
| `Parallel.Server` | Console app | `net10.0` | `Parallel.Shared` |
| `Parallel.Client` | .NET MAUI app | `net10.0-android`, `net10.0-windows10.0.19041.0` | `Parallel.Shared` |
| `Parallel.Client.Linux` | Avalonia desktop app | `net10.0` (`linux-x64`, `linux-arm64`) | `Parallel.Shared`, plus linked files from `Parallel.Client` |

---

## Parallel.Shared

The protocol that the client and server use to talk to each other. It has no UI and no platform dependencies.

Every packet starts with a 9-byte header, `[int32 bodyLength][byte type][int32 sourceId]`, followed by the body. Clients send `sourceId = 0`, and the server fills in the real participant id before it relays the packet.

| Folder / file | Contents |
|---|---|
| `Protocol/PacketType.cs` | All message types: control messages (Hello, Welcome, Chat, Ping…) and media messages (camera, screen, audio) |
| `Protocol/Messages.cs` | Builders and parsers for the control messages |
| `Protocol/MediaCodecs.cs` | Body layouts for camera frames, audio and screen frames |
| `Protocol/PacketBuilder.cs` | Little-endian writer that builds a whole packet into a pooled buffer |
| `Protocol/PooledPacket.cs` | Reference-counted packet in an `ArrayPool` buffer, so one packet can go to many receivers without being copied |
| `Networking/PacketStream.cs` | Reads length-prefixed packets from a stream |
| `Networking/OutboundQueue.cs` | Bounded send queue with priority lanes: control messages first, camera video last |

## Parallel.Server

A console TCP server that works as a **selective forwarding unit (SFU)**. It forwards packets between participants without decoding the media.

| File | Contents |
|---|---|
| `Program.cs` | Entry point: parses the options and runs the server until Ctrl+C |
| `ServerOptions.cs` | Command-line options: `--port` (default 5050), `--bind`, `--speakers` (how many of the loudest participants are heard), plus the idle and write timeouts (30 s and 20 s) |
| `ConferenceServer.cs` | Accepts connections and creates or closes rooms |
| `Room.cs` | One meeting: forwards camera video only to clients that subscribed to it, forwards audio only from the loudest speakers, and handles screen-share keyframes |
| `ClientSession.cs` | One connected participant: a receive loop and a send loop |
| `Log.cs` | Console logging |

```powershell
dotnet run --project source/Parallel.Server -- --port 5050 --speakers 4
```

## Parallel.Client

The .NET MAUI app, for Windows 10 1809+ and Android 8.0+. Code shared by both platforms is in the top-level folders. Platform-specific capture and audio code is in `Platforms/`.

| Folder / file | Contents |
|---|---|
| `App.xaml(.cs)` | The app and its window. On Windows: a custom black title bar with the logo and the page title (`App.SetWindowTitle`) |
| `MauiProgram.cs` | Startup: registers SkiaSharp and the fonts |
| `MauiServices.cs` | Plugs MAUI into the platform-neutral session code: preferences store, UI dispatcher, phone or desktop |
| `Pages/` | `SplashPage` (startup logo), `LobbyPage` (server address, room, devices, quality) and `MeetingPage` (video grid, side card with people and chat, round-button control bar, page arrows, recording banner; uses tabs on phones) |
| `Views/` | `Theme` (the dark color palette), `RoundButton` (colored circle with an icon and a caption), `VideoView` (Skia video renderer), `ParticipantTile` (video or initials, name chip, speaking highlight) and `StatusIcons` (mic, camera, screen and recording icons for one participant) |
| `Session/` | `MeetingSession` (all the state of one meeting), `Participant`, `ClientSettings` (saved user preferences) and `ClientPlatform` (the settings store, UI dispatcher and phone/desktop switch each app provides) |
| `Networking/` | `ConferenceClient`: the TCP connection to the server, with a priority send queue |
| `Media/` | JPEG encoding and decoding, the tile-based screen encoder and decoder (only changed 128×128 tiles are sent), per-participant decoding, and drawing helpers |
| `Capture/` | Platform-independent interfaces for the camera and screen capture (`ICameraCapture`, `IScreenCapture`) and the `MediaPlatform` entry point |
| `Audio/` | `IAudioEngine`: microphone capture and playback of several participants (16 kHz mono PCM16) |
| `Recording/` | `MeetingRecorder` (mixed audio plus a composed 1080p/720p layout) and `AviWriter` (Motion-JPEG + PCM `.avi`, a new file before each 1 GB) |
| `Platforms/Windows/` | GDI screen capture, Windows.Media.Capture camera, the Windows audio engine and Win32 interop |
| `Platforms/Android/` | Camera2 camera, MediaProjection screen capture (with its required foreground service), AudioRecord/AudioTrack audio and the activity |
| `Properties/` | `launchSettings.json`: the Visual Studio debug profile (Windows Machine) |
| `Resources/` | App icon, splash screen, fonts, XAML styles, and SVG images (`ic_*` control-bar icons, `st_*` participant status icons, the logo) |

```powershell
dotnet build source/Parallel.Client -f net10.0-windows10.0.19041.0 -c Release                          # Windows, this PC's processor
dotnet build source/Parallel.Client -f net10.0-windows10.0.19041.0 -c Release "-p:WindowsRid=win-arm64"  # Windows, a chosen processor (win-x64 or win-arm64)
dotnet build source/Parallel.Client -f net10.0-android -c Release                                      # Android
```

Use the `WindowsRid` property rather than `-r`: `-r` also applies to the Android target and breaks its restore.

## Parallel.Client.Linux

The Ubuntu client. MAUI cannot target Linux, so this is an [Avalonia](https://avaloniaui.net) 12 app with the
same look and the same features. It does not copy code: the csproj compiles in `Parallel.Client`'s
platform-neutral folders (`Session/`, `Networking/`, `Media/`, `Recording/`, the `Audio/` and `Capture/`
interfaces) as linked files, and the `ic_*`/`st_*` SVG icons as embedded resources. Only the UI and the
device code are its own. It runs on X11 and Wayland, Ubuntu 22.04 or newer.

| Folder / file | Contents |
|---|---|
| `Program.cs`, `App.cs`, `MainWindow.cs` | Startup (`--version`, `PARALLEL_DEBUG=1` for a console log), dark Fluent theme, the window that switches between lobby and meeting |
| `Pages/` | `LobbyView` and `MeetingView`: the same fields, layout and controls as the MAUI pages |
| `Views/` | `Palette` (colors), `Icons` (SVG → vector image), `VideoView` (Skia renderer), `RoundButton`, `ParticipantTile`, `StatusIcons`, `Dialogs` (message box and list chooser) |
| `Platform/PulseAudioEngine.cs` | Microphone and mixed playback through the PulseAudio simple API (works on PipeWire too) |
| `Platform/GStreamer.cs`, `GstCameraCapture.cs` | V4L2 webcams through a GStreamer `appsink` pipeline |
| `Platform/X11ScreenCapture.cs` | X11 screen capture: XRandR monitors, MIT-SHM, cursor from XFixes |
| `Platform/PortalScreenCast.cs` | Wayland screen sharing: xdg-desktop-portal ScreenCast over D-Bus, then the PipeWire stream through GStreamer |
| `Platform/MediaPlatform.Linux.cs` | Picks the devices for the session (X11 or Wayland), recordings folder, "show in folder" |
| `Platform/JsonSettingsStore.cs` | Settings in `~/.config/parallel/settings.json` |

```bash
dotnet publish source/Parallel.Client.Linux -c Release -r linux-x64 --self-contained -o out/client   # or linux-arm64
```

It builds on Windows too (that is how `releases/build-releases.ps1` makes the `.deb`), but runs only on Linux.
It needs these system libraries, which the `.deb` declares: libX11, libXext, libXrandr, libXfixes,
fontconfig, libpulse, GStreamer 1.0 with the base and good plugins, and gstreamer1.0-pipewire for Wayland.

---

For setup, running the apps and connecting phones, see the main [readme](../README.md). The tests are in [`tests`](../tests).
