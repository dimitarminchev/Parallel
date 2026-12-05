# Source

Source code for **Parallel**. There are three projects. They all target **.NET 10**, and all of them use `Parallel.Shared`.

```
source/
├── Parallel.Shared/   Class library: wire protocol and networking primitives
├── Parallel.Server/   Console TCP conference server (Windows, Linux, macOS)
└── Parallel.Client/   .NET MAUI client app for Windows and Android
```

| Project | Type | Target framework | References |
|---|---|---|---|
| `Parallel.Shared` | Class library | `net10.0` | none |
| `Parallel.Server` | Console app | `net10.0` | `Parallel.Shared` |
| `Parallel.Client` | .NET MAUI app | `net10.0-android`, `net10.0-windows10.0.19041.0` | `Parallel.Shared` |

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
| `Pages/` | `SplashPage` (startup logo), `LobbyPage` (server address, room, devices, quality) and `MeetingPage` (video grid, side card with people and chat, round-button control bar, page arrows, recording banner; uses tabs on phones) |
| `Views/` | `Theme` (the dark color palette), `RoundButton` (colored circle with an icon and a caption), `VideoView` (Skia video renderer), `ParticipantTile` (video or initials, name chip, speaking highlight) and `StatusIcons` (mic, camera, screen and recording icons for one participant) |
| `Session/` | `MeetingSession` (all the state of one meeting), `Participant` and `ClientSettings` (saved user preferences) |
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

---

For setup, running the apps and connecting phones, see the main [readme](../README.md). The tests are in [`tests`](../tests).
