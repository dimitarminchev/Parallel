# Releases

Parallel is a self-hosted video meeting app. One computer runs the **server**. Everyone else runs the **client** and connects to that server's address. Nothing goes through the cloud.

| File | What it is | Runs on |
|---|---|---|
| `parallel-windows-client-1.0-x64.exe` | Client installer | Windows 10 (1809) or later, Intel/AMD 64-bit |
| `parallel-windows-client-1.0-arm64.exe` | Client installer | Windows 11 on ARM (Snapdragon and other ARM64 PCs) |
| `parallel-linux-client-1.0-amd64.deb` | Client package | Ubuntu 22.04 or later (or Debian 12+), Intel/AMD 64-bit |
| `parallel-linux-client-1.0-arm64.deb` | Client package | Ubuntu 22.04 or later (or Debian 12+), ARM64 |
| `parallel-android-client-1.0.apk` | Client app | Android 8.0 or later |
| `parallel-windows-server-1.0-x64.exe` | Server installer | Windows 10 (1809) or later, Intel/AMD 64-bit |
| `parallel-windows-server-1.0-arm64.exe` | Server installer | Windows 11 on ARM |
| `parallel-linux-server-1.0-amd64.deb` | Server package | Ubuntu 20.04 or later (or Debian 11+), Intel/AMD 64-bit |
| `parallel-linux-server-1.0-arm64.deb` | Server package | Ubuntu 20.04 or later (or Debian 11+), ARM64, e.g. Raspberry Pi 4/5 with a 64-bit OS |
| `SHA256SUMS.txt` | Checksums for checking the downloads | |

File names follow `parallel-<system>-<app>-<version>-<processor>`. The Android APK runs on every processor, so it has no processor part.

All packages are self-contained: no .NET or other runtime needs to be installed first.

## Quick start

1. Install the **server** on one machine that stays on during meetings: a Windows PC or an Ubuntu machine.
2. Note the server's address: its LAN IP (for example `192.168.1.20`), port `5050`.
3. Install the **client** on each Windows PC, Ubuntu PC or Android phone. Enter the server address, your name and a
   room name, then click **Join meeting**. Everyone who enters the same room name is in the same meeting.

All devices must be on the same network (the same Wi-Fi or LAN) unless the server's port is reachable
from outside.

## Windows

### Which file?

Most PCs need **x64**. Choose **arm64** only for an ARM PC: open **Settings → System → About** and look at
*System type*: "ARM-based processor" means arm64. The x64 versions also run on ARM PCs, but more slowly,
and Setup refuses an arm64 package on an x64 PC.

### Install

1. Run `parallel-windows-client-1.0-<x64|arm64>.exe` (client) or
   `parallel-windows-server-1.0-<x64|arm64>.exe` (server).
2. The installers are not code-signed, so Windows SmartScreen may show "Windows protected your PC".
   Click **More info**, then **Run anyway**.
3. Setup installs for the current user, so no administrator rights are needed. It goes to
   `%LOCALAPPDATA%\Programs\Parallel` (or `...\Parallel Server`) and adds Start menu and desktop shortcuts.
4. **Server only:** Setup asks whether to allow connections through Windows Firewall. Answer **Yes** and
   approve the administrator prompt. Otherwise other devices cannot connect.

To update, run the newer Setup; it replaces the old version. To uninstall, go to
**Settings → Apps → Installed apps → Parallel** (or Parallel Server) → **Uninstall**.
Recordings in `Videos\Parallel Recordings` are kept.

### Run the server

The **Parallel Server** shortcut opens a console window that logs joins, leaves and traffic every
30 seconds. Close the window or press **Ctrl+C** to stop it.

To find the PC's address, run `ipconfig` and look for the *IPv4 Address* of the Wi-Fi or Ethernet adapter.

Options, for a shortcut or a command prompt in the install folder:

```
Parallel.Server.exe --port 5050 --speakers 4 --bind 0.0.0.0
```

- `--port`: the TCP port (default 5050).
- `--speakers`: how many of the loudest people are heard at once in each room (default 4).
- `--bind`: which network address to listen on (default: all).

If you skipped the firewall question during Setup, add the rule later from an administrator PowerShell:

```powershell
New-NetFirewallRule -DisplayName "Parallel Server" -Direction Inbound -Protocol TCP -LocalPort 5050 -Action Allow
```

## Linux (Ubuntu) server

### Install

Check the processor type with `dpkg --print-architecture` (`amd64` or `arm64`), then install the matching
package:

```bash
sudo apt install ./parallel-linux-server-1.0-amd64.deb
```

The server starts straight away as the systemd service `parallel-server`, and again at every boot. It runs
as an unprivileged, temporary system user. The program is installed in `/opt/parallel-server`.

### Manage the service

```bash
systemctl status parallel-server          # is it running?
journalctl -u parallel-server -f          # live log: joins, leaves, traffic every 30 s
sudo systemctl restart parallel-server    # after changing the options
sudo systemctl disable --now parallel-server   # stop it and don't start at boot
```

The options are in `/etc/default/parallel-server`:

```bash
PARALLEL_SERVER_ARGS="--port 5050 --speakers 4"
```

They are the same as on Windows (`--port`, `--speakers`, `--bind`). Your changes are kept when you update.

To find the machine's address, run `hostname -I`. If the firewall is on, open the port:

```bash
sudo ufw allow 5050/tcp
```

To run the server by hand instead (for example to try other options), stop the service and run
`parallel-server --port 5050`.

### Update and uninstall

Install the newer `.deb` the same way; it replaces the old version and restarts the service.
To uninstall: `sudo apt remove parallel-server`. `sudo apt purge parallel-server` also deletes
`/etc/default/parallel-server`.

## Linux (Ubuntu) client

### Install

Check the processor type with `dpkg --print-architecture` (`amd64` or `arm64`), then:

```bash
sudo apt install ./parallel-linux-client-1.0-amd64.deb
```

`apt` also installs what the client needs: PulseAudio client libraries, GStreamer (camera and Wayland screen
sharing) and the X11 libraries. Start **Parallel** from the app menu, or run `parallel-client`. The program is
installed in `/opt/parallel-client`.

### Use

- Works on the standard Ubuntu desktop with either Wayland (the default) or X11 ("Ubuntu on Xorg").
- **Screen sharing on Wayland:** the system's own dialog asks which screen or window to share, every time you
  start sharing. On X11 the client lists the monitors itself.
- Camera: any webcam that Linux supports (V4L2). If it does not appear, check that your user is in the
  `video` group.
- Settings are kept in `~/.config/parallel/settings.json`; recordings go to `~/Videos/Parallel Recordings`.
- Problems: run `PARALLEL_DEBUG=1 parallel-client` in a terminal to see a log.

To update, install the newer `.deb` the same way. To uninstall: `sudo apt remove parallel-client`
(your settings and recordings are kept).

## Android client

### Install

1. Copy the APK to the phone (USB, email, cloud drive), or install from a PC with
   `adb install parallel-android-client-1.0.apk`.
2. Open the APK on the phone. If asked, allow your file manager or browser to **install unknown apps**.
3. Google Play Protect may say the app is from an unknown developer. Tap **More details → Install anyway**.
4. If a development build of Parallel is already on the phone, uninstall it first. A build signed with a
   different key cannot be installed over it.

### Use

- Enter the **server's LAN IP**, not `localhost`. Phones on the same Wi-Fi as the server work directly.
  In the Android emulator, use `10.0.2.2` to reach the PC that runs the emulator.
- The app asks for camera and microphone access the first time you turn them on, and for screen-capture
  consent each time you share your screen.
- Android turns the camera off while the app is in the background. Turn it back on when you return.
  Audio, screen sharing and incoming video keep working.
- Recordings are saved in `Android/data/com.parallel.client/files/Movies/Parallel Recordings`. After a
  recording stops, **Share** sends the files to Drive, email or another app.

## Formats and compatibility

- All packages are version 1.0 and work with each other: any client can join any server, whatever the
  operating system or processor.
- Recordings are `.avi` files (MJPEG video + PCM audio). They play in VLC, Windows Media Player /
  Movies & TV, and ffmpeg. Long recordings are split into parts of about 1 GB each.
- Traffic is not encrypted and rooms have no passwords. Use Parallel on networks you trust, or through
  a VPN.

## Checking the downloads

Compare the result with the matching line in `SHA256SUMS.txt`:

```powershell
Get-FileHash .\parallel-windows-client-1.0-x64.exe -Algorithm SHA256   # Windows
```

```bash
sha256sum -c SHA256SUMS.txt --ignore-missing                                  # Linux, in this folder
```

## Rebuilding these packages (maintainers)

```
releases/
├── *.exe, *.deb, *.apk, SHA256SUMS.txt   the packages (built by the script)
├── build-releases.ps1                    builds every package into this folder
├── readme.md                             this file
├── windows/                              Setup scripts packed into each Windows installer (install, uninstall, silent /Q mode)
├── linux/                                server: systemd unit, default options, maintainer scripts; client: desktop entry
└── android/                              APK signing key and its password file (private, see below)
```

On Windows, with PowerShell 7.4 or later and the .NET 10 SDK with the `maui-windows` and `android`
workloads, run from the repository root:

```powershell
pwsh -File .\releases\build-releases.ps1                # version from the client project
pwsh -File .\releases\build-releases.ps1 -Version 1.1
```

The script publishes the server and the clients (MAUI for Windows and Android, Avalonia for Linux) for each target and builds the Windows installers with
IExpress (part of Windows). It writes the `.deb` packages directly, so no Linux machine is needed. It then
replaces every `.exe`, `.deb` and `.apk` in this folder and `SHA256SUMS.txt`. When you release a new version,
also raise `ApplicationDisplayVersion` and `ApplicationVersion` in the client project, so phones accept the
APK as an update.

**Signing.** The APK is signed with `android/parallel-release.keystore`. The script reads its
password from `android/keystore.properties`. Keep both files private and backed up: Android
accepts an update only when it is signed with the same key, so if the key is lost, users must uninstall and
reinstall. `.gitignore` keeps `android/` out of the repository. Before you share or upload this
`releases` folder, remove `android/`, or hand out only the packages, `SHA256SUMS.txt` and this readme.
