# Tests

`Parallel.Tests` is one xUnit project (.NET 10). It has 182 tests in four folders: one for each project and one for the builds.

```
tests/
├── Parallel.Tests.csproj   the test project (also compiles in the MAUI-free client files, see below)
├── Shared/                 ProtocolTests, MessagesTests, PacketTests, NetworkingTests
├── Server/                 ServerOptionsTests, RoomRelayTests, ServerIntegrationTests
├── Client/                 ConferenceClientTests, ClientModelTests, MediaPipelineTests, MediaTests, SettingsStoreTests
├── Builds/                 ProjectStructureTests, ReleasePackageTests
├── Infrastructure/         TestServer.cs: shared helpers
├── readme.md               this file
└── results.md              the results of the last full test run
```

| Folder | Tests | What it covers |
|---|---:|---|
| [Shared/](Shared) | 51 | `Parallel.Shared`: packet header and body encoding, every message type, media codecs, reassembling a stream from small pieces, the prioritized send queue |
| [Server/](Server) | 38 | `Parallel.Server`: command-line options, handshake checks, how a room relays chat, media state, camera/screen/audio and active speakers, room and traffic counters |
| [Client/](Client) | 41 | `Parallel.Client`: the network client against a real server, the participant and chat models, video frame hand-off, camera/screen decoding, tile layout and drawing, meeting recording to AVI, the settings stores (including the Linux client's JSON file) |
| [Builds/](Builds) | 52 | The solution and [releases/](../releases): projects, linked files, icons, the `releases/windows` and `releases/linux` installer sources, and every package's name, checksum and contents |
| [Infrastructure/](Infrastructure) | – | Helpers: an in-process server on a free port, a raw protocol client, `Eventually` (waits for a condition), and `Repo` (finds the repository root) |

## Running

From the repository root:

```powershell
dotnet test tests -c Release
```

One folder or class only:

```powershell
dotnet test tests --filter "FullyQualifiedName~RoomRelayTests"
dotnet test tests --filter "FullyQualifiedName~ReleasePackageTests"
```

The tests run in about 3 seconds. They need no network access beyond `127.0.0.1`, and no camera, microphone or emulator.

## How the projects are tested

- **Shared** and **Server** are ordinary project references.
- **Server** tests start the real `ConferenceServer` on port 0 (a free port) inside the test process. They then connect over TCP like a real client would. Each test gets its own server.
- **Client**: the app is a MAUI project for Windows and Android, which a plain `net10.0` test project cannot reference. So [Parallel.Tests.csproj](Parallel.Tests.csproj) compiles in the client files that do not use MAUI: networking, session models, media and recording. A test in `Builds/` makes sure those files never start using MAUI. The UI pages, capture and audio devices are platform code and are not unit tested.
- **Builds** read files from the repository. They do not run the build.
  - `ProjectStructureTests` checks:
    - the solution lists exactly Shared, Server, Client, Client.Linux and Tests
    - every icon either client uses has a valid SVG, and the Linux client's linked shared files exist and do not use MAUI
    - the Android signing keys are git-ignored
    - the Linux installer scripts use LF line endings
    - the server accepts the systemd service's default arguments
  - `ReleasePackageTests` reads the packages in `releases/` for the version in `Parallel.Client.csproj`:
    - `SHA256SUMS.txt` matches every file
    - Windows installers: valid self-extracting executables
    - `.deb`: valid ar/tar layout, root ownership, file modes, symlink, systemd unit or desktop entry, dependencies, conffiles, md5sums, and an ELF binary for the right processor (server and client packages)
    - `.apk`: has the manifest, dex code and SkiaSharp native libraries, and is signed with the v2+ scheme

## When a Builds test fails

- After changing the version or anything that ships, rebuild the packages:

  ```powershell
  pwsh releases/build-releases.ps1
  ```

  Then run the tests again. `ReleasePackageTests` fails on purpose when `releases/` is out of date or a package is missing.
- After adding an icon, put the SVG in `source/Parallel.Client/Resources/Images`. The file name may only contain lowercase letters, digits and `_`.
- After adding a client file that does not use MAUI, add a `<Compile Include=… Link=…>` line for it in `Parallel.Tests.csproj` if you want to test it.

## Writing new tests

- Put each test in the folder of the project it covers. Use the `Parallel.Tests` namespace.
- For anything that talks to the server, use `TestServer.StartAsync()` and `JoinAsync(name, room)` from `Infrastructure/TestServer.cs`. Do not use fixed delays to wait for a result. Use `client.WaitForAsync(type)` or `Eventually.TrueAsync(...)` instead.
- Release every `PooledPacket` you create or receive, unless you hand it to code that takes ownership of it.
