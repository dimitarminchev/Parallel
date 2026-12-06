# <img align="left" width="36" height="36" src="images/logo.png" hspace="3" /> Parallel

**Parallel** is a free, open-source, self-hosted video conferencing platform.
It's built with .NET 10 and uses a TCP client/server socket protocol, 
with no third-party media servers or cloud services.

![Parallel](images/parallel.png)

| Feature | How it works |
|---|---|
| Screen sharing, high resolution and fps | Captures the monitor at native resolution, at 15, 30 or 60 fps. The screen is split into 128×128 tiles and only changed tiles are JPEG-encoded, in parallel. A static screen costs almost nothing, and the cursor is included. |
| Meeting recording | Records the mixed audio of everyone, including your own mic, plus a composed 1080p/720p layout (the presenter's screen with speakers, or the participant grid). Output is MJPEG + PCM `.avi` files that play in VLC, Movies & TV and ffmpeg. |
| Camera | Uses Windows MediaCapture, Android Camera2 (front/back) or V4L2 through GStreamer on Linux, and lets you pick a device. Video is sent at 360p to 1080p. |
| Unlimited participants | The server works as a *selective forwarding unit*. Each client receives camera video only for the tiles it shows (paged, 9 per page). Audio is forwarded only from the N loudest speakers. Every queue is bounded. Per-client bandwidth therefore stays flat as the room grows. |
| Unlimited time | There are no session limits, only a keep-alive. A recording rolls over to `_part002.avi`, `_part003.avi` and so on before 1 GB, so it can run indefinitely. |
| Also included | Microphone audio, active-speaker highlighting, chat, a "recording in progress" banner shown to everyone, and live stats (RTT, resolution, Mbit/s). |

## Repository layout

```
Parallel.sln          The solution: the four projects in source/ and the test project
source/               Source code (see source/readme.md)
├── Parallel.Shared   Wire protocol, packet framing, pooled ref-counted buffers, priority send queue
├── Parallel.Server   Console TCP server: rooms, SFU forwarding, active-speaker selection
├── Parallel.Client   .NET MAUI app (Windows + Android): UI, codecs, recording; platform capture/audio under Platforms/
└── Parallel.Client.Linux  Avalonia desktop app for Ubuntu: same session/media code, Linux capture/audio (PulseAudio, GStreamer, X11, portal)
tests/                xUnit tests for Shared, Server, Client and the release packages (see tests/readme.md)
releases/             Ready-to-install packages for Windows, Ubuntu and Android, and the script that builds them (see releases/readme.md)
images/               Logo and screenshot used by this readme
```

## Install

To use Parallel without building it, take the packages from [releases/](releases): Windows installers (x64 and
ARM64) for the client and the server, `.deb` client and server packages for Ubuntu (amd64 and arm64) and an Android `.apk`.
[releases/readme.md](releases/readme.md) explains how to install each one.

## Run it from source

Requirements: the .NET 10 SDK (or newer) with the MAUI workload (`dotnet workload install maui-windows`), on Windows 10 1809+.

```powershell
# 1. Start the server (default port 5050, listens on all interfaces)
dotnet run --project source/Parallel.Server -- --port 5050 --speakers 4

# 2. Start one or more clients (on this or other machines)
dotnet build source/Parallel.Client -f net10.0-windows10.0.19041.0 -c Release
source\Parallel.Client\bin\Release\net10.0-windows10.0.19041.0\win-x64\Parallel.Client.exe     # win-arm64 on an ARM PC

# 3. Tests
dotnet test tests

# 4. Release packages (PowerShell 7.4+, see releases/readme.md)
pwsh -File releases/build-releases.ps1
```

In the client, enter the server address and a room name and click **Join meeting**. Everyone who uses the
same room name is in the same meeting. Remote clients need TCP port 5050 open in the server's firewall.

Recordings are saved to `Videos\Parallel Recordings`.

## Ubuntu Linux client

MAUI has no Linux target, so the Linux client is a separate [Avalonia](https://avaloniaui.net) app,
[source/Parallel.Client.Linux](source/Parallel.Client.Linux). It compiles in the same session, networking, media
and recording code as the MAUI client and adds Linux capture and audio. It runs on Ubuntu 22.04 or newer,
on X11 or Wayland.

```bash
sudo apt install ./parallel-linux-client-1.0-amd64.deb     # or the arm64 package
parallel-client                                             # or "Parallel" in the app menu
```

From source (any OS with the .NET 10 SDK; run it on Linux):

```bash
dotnet publish source/Parallel.Client.Linux -c Release -r linux-x64 --self-contained -o out/client
./out/client/Parallel.Client
```

- Microphone and speakers: PulseAudio (or PipeWire's PulseAudio service, the Ubuntu default).
- Camera: any V4L2 webcam, read through GStreamer.
- Screen sharing: X11 reads the monitor directly (MIT-SHM). On Wayland, the system's screen-sharing dialog
  asks what to share (xdg-desktop-portal and PipeWire).
- Settings: `~/.config/parallel/settings.json`. Recordings: `~/Videos/Parallel Recordings`.
- `PARALLEL_DEBUG=1 parallel-client` prints diagnostics to the terminal.

## Android

Requirements: the MAUI Android workload (`dotnet workload install maui-android`), plus an Android 8.0+ phone
with USB debugging enabled (Settings → About phone → tap *Build number* 7 times → Developer options → USB debugging).

```powershell
# List connected devices, then build and install on one of them
& "$env:LOCALAPPDATA\Android\Sdk\platform-tools\adb.exe" devices
dotnet build source/Parallel.Client -f net10.0-android -t:Install "-p:AdbTarget=-s <device-serial>"

# A Release APK that can be copied to any phone and installed directly
dotnet publish source/Parallel.Client -f net10.0-android -c Release
```

Use `-t:Install` (not `dotnet run`) for Debug builds. Debug uses Fast Deployment, which only works when
the app is installed by the build.

**Connecting from a phone.** The phone must reach the server over the network:

- On the same Wi-Fi, enter the PC's LAN IP address (for example `192.168.3.35`), not `localhost`.
- Allow the port in the PC's firewall (run once in an elevated PowerShell):
  `New-NetFirewallRule -DisplayName "Parallel server" -Direction Inbound -Protocol TCP -LocalPort 5050 -Action Allow`
- In the Android emulator, use `10.0.2.2`, which is the host PC.
- Over USB without Wi-Fi, run `adb reverse tcp:5050 tcp:5050` and use `127.0.0.1`.

**Phone layout.** Phones show Video, People and Chat tabs, a 2×2 grid (4 tiles per page), and a bottom
control bar. Rotating to landscape widens the grid. The screen stays on during a meeting, and Back asks
before leaving.

**Android behaviour to know about:**

- Audio uses the voice-communication path, so the phone's echo canceller and noise suppressor apply.
  Output goes to the loudspeaker unless a headset is connected.
- Android blocks the camera while the app is in the background. The camera turns off when you switch away;
  turn it back on when you return. Microphone, screen sharing and incoming media keep working.
- Screen sharing asks for consent each time (an Android rule). On Android 14+ you can choose the whole
  screen or a single app. A "Parallel is sharing your screen" notification shows while sharing.
- Recordings default to 720p/15 fps and are saved in the app's folder
  (`Android/data/com.parallel.client/files/Movies/Parallel Recordings`). After a recording, **Share**
  sends the files to another app (Drive, Files, email and so on).

## Architecture

```
 Client A ──TCP──┐                      ┌──TCP── Client C
                 │   ConferenceServer   │
 Client B ──TCP──┼──► Room "team" ──────┼──TCP── Client D …
                 │   • camera: only to subscribers of that participant
                 │   • audio:  only from the top-N speakers
                 │   • screen: to everyone; a late joiner or a dropped frame triggers a keyframe request
```

**Wire format.** Every packet has a 9-byte header followed by the body:
`[int32 bodyLength][byte type][int32 sourceId][body…]`.
Clients send `sourceId = 0` and the server stamps the real participant id, so senders cannot be spoofed.
Each media packet is relayed without copying: one pooled, ref-counted buffer is fanned out to every receiver.

**Back-pressure.** Each connection has a four-lane outbound queue: control, then audio, then screen, then camera.
When a slow receiver's lane is full, its oldest media packet is dropped. That slow receiver cannot stall
the room. A dropped screen delta makes the server ask the presenter for a keyframe. On the sending side,
the presenter skips captures while its socket is backed up. The encoder diffs against the last frame it
*sent*, so a skipped capture never corrupts the picture.

**Recording sync.** The audio playback clock drives the recording. Each time enough audio samples have
been written for one video frame, the latest composed frame is written. Audio and video stay in sync over
any length of meeting.

## Current limits and next steps

- **Codec.** Video uses JPEG (MJPEG for cameras, dirty-tile JPEG for screens). That is excellent for
  screen content, but a camera at 720p30 needs roughly 5–10 Mbit/s. Next step: hardware H.264/HEVC through
  Media Foundation behind the same `ScreenEncoder`/`CameraFrameCodec` interfaces.
- **Scale.** No participant cap is enforced. The real ceiling is the server's network bandwidth, because
  a screen share is sent once per viewer. Beyond one machine's capacity, rooms would need cascading
  servers, which is not implemented.
- **Security.** Traffic is plain TCP with no authentication. Add `SslStream` (TLS) and room passwords or
  tokens before using this over the internet.
- **Audio.** Audio is uncompressed 16 kHz PCM (256 kbit/s per active speaker). Windows has no echo
  cancellation, so use headphones there; Android uses the phone's built-in canceller. Opus would cut the
  bandwidth about tenfold.
- **Capture.** Screen capture uses GDI BitBlt. Windows.Graphics.Capture (GPU) would lower CPU use at
  4K/60 and supports per-window capture.
- **Platforms.** The clients target Windows, Android and Linux. Capture and audio are behind `ICameraCapture`,
  `IScreenCapture` and `IAudioEngine` (wired up in `MediaPlatform`), so iOS and macOS implementations can
  be added under `Platforms/`. The Linux client keeps its own UI in Avalonia.
- **Android.** JPEG encoding of the camera runs on the CPU. On older phones, lower the camera quality in the
  lobby. MediaCodec H.264 would remove most of that load.
