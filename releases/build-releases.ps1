#Requires -Version 7.4
<#
.SYNOPSIS
    Builds every Parallel release package into this folder (releases), with no subfolders:
      parallel-windows-client-<ver>-x64.exe      Windows client installer, x64 (self-contained)
      parallel-windows-client-<ver>-arm64.exe    Windows client installer, ARM64 (self-contained)
      parallel-windows-server-<ver>-x64.exe      Windows server installer, x64 (self-contained)
      parallel-windows-server-<ver>-arm64.exe    Windows server installer, ARM64 (self-contained)
      parallel-linux-client-<ver>-amd64.deb            Ubuntu/Debian client package, x86-64
      parallel-linux-client-<ver>-arm64.deb            Ubuntu/Debian client package, ARM64
      parallel-linux-server-<ver>-amd64.deb            Ubuntu/Debian server package, x86-64
      parallel-linux-server-<ver>-arm64.deb            Ubuntu/Debian server package, ARM64
      parallel-android-client-<ver>.apk                Android client
      SHA256SUMS.txt                                   checksums of all packages
.NOTES
    Needs: PowerShell 7.4+, the .NET 10 SDK with the maui-windows and android workloads, Windows (for IExpress),
    and android\keystore.properties + the keystore it names (see readme.md in this folder).
    Installer sources: windows\ (Setup scripts), linux\ (systemd unit, default options and
    maintainer scripts of the server; the client's .desktop entry) and android\ (APK signing key).
    The .deb files are written directly (no Linux tools needed).
#>
param([string]$Version)

$ErrorActionPreference = 'Stop'
$releases = $PSScriptRoot
$root = Split-Path -Parent $releases   # repository root
Set-Location $root

if (-not $Version) {
    $Version = ([xml](Get-Content source\Parallel.Client\Parallel.Client.csproj)).Project.PropertyGroup |
        ForEach-Object { $_.ApplicationDisplayVersion } | Where-Object { $_ } | Select-Object -First 1
}
$stage = Join-Path ([IO.Path]::GetTempPath()) 'parallel-release'
$buildTime = [DateTimeOffset]::UtcNow
Write-Host "Building Parallel $Version" -ForegroundColor Cyan

function Invoke-Dotnet {
    & dotnet @args -nologo -v:q
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) $($args[1]) failed (exit $LASTEXITCODE)" }
}

# ---------------------------------------------------------------- Android signing key
$propsFile = Join-Path $releases 'android\keystore.properties'
if (-not (Test-Path $propsFile)) { throw "Missing $propsFile. See releases\readme.md, 'Signing'." }
$sign = @{}
Get-Content $propsFile | Where-Object { $_ -match '^\s*([^#=]+?)\s*=\s*(.*?)\s*$' } | ForEach-Object { $sign[$Matches[1]] = $Matches[2] }
$keystore = Join-Path (Split-Path -Parent $propsFile) $sign.AndroidSigningKeyStore   # relative to android\
if (-not (Test-Path $keystore)) { throw "Keystore not found: $keystore" }
$signArgs = @(
    '-p:AndroidKeyStore=true'
    "-p:AndroidSigningKeyStore=$keystore"
    "-p:AndroidSigningKeyAlias=$($sign.AndroidSigningKeyAlias)"
    "-p:AndroidSigningStorePass=$($sign.AndroidSigningStorePass)"
    "-p:AndroidSigningKeyPass=$($sign.AndroidSigningKeyPass)"
    '-p:AndroidPackageFormat=apk'
)

# ---------------------------------------------------------------- publish
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $stage | Out-Null

$windowsArchs = 'x64', 'arm64'
$linuxArchs = @(@{ Rid = 'linux-x64'; Deb = 'amd64' }, @{ Rid = 'linux-arm64'; Deb = 'arm64' })
$step = 0; $steps = 2 * $windowsArchs.Count + 2 * $linuxArchs.Count + 1

foreach ($arch in $windowsArchs) {
    Write-Host "$((++$step))/$steps Windows server $arch (self-contained single exe)"
    Invoke-Dotnet publish source/Parallel.Server -c Release -r "win-$arch" --self-contained true `
        '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:DebugType=none' -o "$stage\server-win-$arch"

    Write-Host "$((++$step))/$steps Windows client $arch (self-contained, includes the Windows App SDK)"
    # Not -r: restore would apply that RID to the Android target too. WindowsRid sets it for Windows only (see the csproj).
    Invoke-Dotnet publish source/Parallel.Client -f net10.0-windows10.0.19041.0 -c Release "-p:WindowsRid=win-$arch" `
        '-p:SelfContained=true' '-p:WindowsAppSDKSelfContained=true' '-p:WindowsPackageType=None' '-p:DebugType=none' -o "$stage\client-win-$arch"
}

foreach ($linux in $linuxArchs) {
    Write-Host "$((++$step))/$steps Linux server $($linux.Rid) (self-contained)"
    # Native runtime libraries stay next to the executable (no self-extraction), so the systemd
    # service can run from a read-only /opt. Invariant globalization drops the libicu dependency.
    Invoke-Dotnet publish source/Parallel.Server -c Release -r $linux.Rid --self-contained true `
        '-p:PublishSingleFile=true' '-p:InvariantGlobalization=true' '-p:DebugType=none' -o "$stage\server-$($linux.Rid)"

    Write-Host "$((++$step))/$steps Linux client $($linux.Rid) (self-contained)"
    # A plain folder (not single-file): the .NET runtime, Avalonia and Skia libraries go to /opt/parallel-client.
    Invoke-Dotnet publish source/Parallel.Client.Linux -c Release -r $linux.Rid --self-contained true `
        "-p:Version=$Version" '-p:DebugType=none' -o "$stage\client-$($linux.Rid)"
}

Write-Host "$((++$step))/$steps Android client APK"
Invoke-Dotnet publish source/Parallel.Client -f net10.0-android -c Release @signArgs -o "$stage\client-android"

# ---------------------------------------------------------------- Windows installers (IExpress, built into Windows)
function New-Installer([hashtable]$Product, [string]$PublishDir, [string]$SetupPath) {
    $pkg = Join-Path $stage "pkg-$($Product.Id)-$($Product.Arch)"
    New-Item -ItemType Directory -Force $pkg | Out-Null
    Copy-Item "$releases\windows\install.ps1", "$releases\windows\uninstall.ps1", "$releases\windows\install.cmd" $pkg

    $psd = "@{`r`n" + (($Product.GetEnumerator() | Sort-Object Name | ForEach-Object {
        $value = if ($_.Value -is [bool]) { if ($_.Value) { '$true' } else { '$false' } } else { "'$($_.Value)'" }
        "    $($_.Name) = $value"
    }) -join "`r`n") + "`r`n}`r`n"
    [IO.File]::WriteAllText((Join-Path $pkg 'product.psd1'), $psd)

    [IO.Compression.ZipFile]::CreateFromDirectory($PublishDir, (Join-Path $pkg 'app.zip'), 'Optimal', $false)

    $files = 'install.cmd', 'install.ps1', 'uninstall.ps1', 'product.psd1', 'app.zip'
    $sed = @"
[Version]
Class=IEXPRESS
SEDVersion=3
[Options]
PackagePurpose=InstallApp
ShowInstallProgramWindow=1
HideExtractAnimation=0
UseLongFileName=1
InsideCompressed=0
CAB_FixedSize=0
CAB_ResvCodeSigning=0
RebootMode=N
InstallPrompt=%InstallPrompt%
DisplayLicense=%DisplayLicense%
FinishMessage=%FinishMessage%
TargetName=%TargetName%
FriendlyName=%FriendlyName%
AppLaunched=%AppLaunched%
PostInstallCmd=%PostInstallCmd%
AdminQuietInstCmd=%AdminQuietInstCmd%
UserQuietInstCmd=%UserQuietInstCmd%
SourceFiles=SourceFiles
[Strings]
InstallPrompt=
DisplayLicense=
FinishMessage=
TargetName=$SetupPath
FriendlyName=$($Product.Name) Setup
AppLaunched=cmd /c install.cmd
PostInstallCmd=<None>
AdminQuietInstCmd=cmd /c install.cmd -Quiet
UserQuietInstCmd=cmd /c install.cmd -Quiet
$(($files | ForEach-Object -Begin { $i = 0 } -Process { "FILE$i=`"$_`""; $i++ }) -join "`r`n")
[SourceFiles]
SourceFiles0=$pkg\
[SourceFiles0]
$(($files | ForEach-Object -Begin { $i = 0 } -Process { "%FILE$i%="; $i++ }) -join "`r`n")
"@
    $sedPath = Join-Path $stage "$($Product.Id)-$($Product.Arch).sed"
    [IO.File]::WriteAllText($sedPath, $sed)
    $proc = Start-Process "$env:WINDIR\System32\iexpress.exe" -ArgumentList '/N', '/Q', $sedPath -Wait -PassThru -WindowStyle Hidden
    if (-not (Test-Path $SetupPath)) { throw "IExpress failed to create $SetupPath (exit $($proc.ExitCode))" }
}

# ---------------------------------------------------------------- Debian packages (written directly: ar + tar.gz)
function ConvertTo-LfBytes([string]$Path) {
    [Text.UTF8Encoding]::new($false).GetBytes(((Get-Content $Path -Raw) -replace "`r`n", "`n"))
}

<# Entries: @{ Name = './x'; Type = 'Dir' | 'File' | 'Link'; Mode = <unix mode as int>; Bytes | Source | Target } #>
function New-TarGz([object[]]$Entries) {
    $buffer = [IO.MemoryStream]::new()
    $gzip = [IO.Compression.GZipStream]::new($buffer, [IO.Compression.CompressionLevel]::SmallestSize, $true)
    $tar = [System.Formats.Tar.TarWriter]::new($gzip, [System.Formats.Tar.TarEntryFormat]::Gnu, $true)
    foreach ($e in $Entries) {
        $type = switch ($e.Type) {
            'Dir' { [System.Formats.Tar.TarEntryType]::Directory }
            'Link' { [System.Formats.Tar.TarEntryType]::SymbolicLink }
            default { [System.Formats.Tar.TarEntryType]::RegularFile }
        }
        $entry = [System.Formats.Tar.GnuTarEntry]::new($type, $e.Name)
        $entry.Mode = [IO.UnixFileMode]$e.Mode
        $entry.Uid = 0; $entry.Gid = 0; $entry.UserName = 'root'; $entry.GroupName = 'root'
        $entry.ModificationTime = $buildTime
        $data = $null
        if ($e.Type -eq 'Link') { $entry.LinkName = $e.Target }
        elseif ($e.Type -eq 'File') {
            $data = if ($e.Source) { [IO.File]::OpenRead($e.Source) } else { [IO.MemoryStream]::new([byte[]]$e.Bytes) }
            $entry.DataStream = $data
        }
        $tar.WriteEntry($entry)
        if ($data) { $data.Dispose() }
    }
    $tar.Dispose(); $gzip.Dispose()
    return , $buffer.ToArray()
}

function New-ArArchive([string]$Path, [object[]]$Members) {
    $out = [IO.File]::Create($Path)
    try {
        $ascii = [Text.Encoding]::ASCII
        $magic = $ascii.GetBytes("!<arch>`n"); $out.Write($magic, 0, $magic.Length)
        foreach ($m in $Members) {
            # name(16) mtime(12) uid(6) gid(6) mode(8, octal) size(10) then the two bytes "`" and "\n"
            $header = '{0,-16}{1,-12}{2,-6}{3,-6}{4,-8}{5,-10}' -f $m.Name, $buildTime.ToUnixTimeSeconds(), 0, 0, '100644', $m.Bytes.Length
            $bytes = $ascii.GetBytes($header + [char]0x60 + "`n")
            if ($bytes.Length -ne 60) { throw "Bad ar header for $($m.Name)" }
            $out.Write($bytes, 0, 60)
            $out.Write($m.Bytes, 0, $m.Bytes.Length)
            if ($m.Bytes.Length % 2) { $out.WriteByte(10) }   # members are 2-byte aligned
        }
    }
    finally { $out.Dispose() }
}

<#
  One Debian package. $Spec: Package, DebArch, DebPath, PublishDir (installed to AppDir), AppDir ('/opt/<package>'),
  Executables (file names in PublishDir that get mode 0755), Links (@{ Path = 'usr/bin/x'; Target = '/opt/...' }),
  Extras (@{ Path = 'etc/...'; Bytes = ... }), Fields (control fields after Installed-Size, as text),
  Description (text, continuation lines start with a space), ConfFiles, Scripts (maintainer scripts in linux\).
#>
function New-Deb([hashtable]$Spec) {
    $dirMode = 0x1ED; $fileMode = 0x1A4; $linkMode = 0x1FF   # 0755, 0644, 0777
    $app = $Spec.AppDir
    $files = [Collections.Generic.List[object]]::new()
    $md5 = [Text.StringBuilder]::new()
    $installedBytes = 0L

    foreach ($file in Get-ChildItem $Spec.PublishDir -File | Sort-Object Name) {
        $mode = if ($file.Name -in $Spec.Executables) { $dirMode } else { $fileMode }
        $files.Add(@{ Name = ".$app/$($file.Name)"; Type = 'File'; Mode = $mode; Source = $file.FullName })
        [void]$md5.Append("$((Get-FileHash $file.FullName -Algorithm MD5).Hash.ToLowerInvariant())  $($app.TrimStart('/'))/$($file.Name)`n")
        $installedBytes += $file.Length
    }
    foreach ($link in $Spec.Links) { $files.Add(@{ Name = "./$($link.Path)"; Type = 'Link'; Mode = $linkMode; Target = $link.Target }) }
    foreach ($extra in $Spec.Extras) {
        $files.Add(@{ Name = "./$($extra.Path)"; Type = 'File'; Mode = $fileMode; Bytes = $extra.Bytes })
        [void]$md5.Append("$([Convert]::ToHexString([Security.Cryptography.MD5]::HashData($extra.Bytes)).ToLowerInvariant())  $($extra.Path)`n")
        $installedBytes += $extra.Bytes.Length
    }

    # Every parent directory, root first, so tar creates them with root ownership and mode 0755.
    $dirs = [Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
    [void]$dirs.Add('./')
    foreach ($f in $files) {
        $parts = $f.Name.TrimStart('.', '/').Split('/')
        for ($i = 1; $i -lt $parts.Length; $i++) { [void]$dirs.Add('./' + (($parts[0..($i - 1)]) -join '/') + '/') }
    }
    $entries = [Collections.Generic.List[object]]::new()
    foreach ($d in $dirs) { $entries.Add(@{ Name = $d; Type = 'Dir'; Mode = $dirMode }) }
    $entries.AddRange($files)

    $control = (@"
Package: $($Spec.Package)
Version: $Version
Architecture: $($Spec.DebArch)
Maintainer: Parallel <noreply@parallel.invalid>
Installed-Size: $([Math]::Ceiling($installedBytes / 1KB))
$($Spec.Fields.Trim())
Description: $($Spec.Description.Trim())

"@) -replace "`r`n", "`n"
    $utf8 = [Text.UTF8Encoding]::new($false)
    $controlEntries = [Collections.Generic.List[object]]::new()
    $controlEntries.Add(@{ Name = './'; Type = 'Dir'; Mode = $dirMode })
    $controlEntries.Add(@{ Name = './control'; Type = 'File'; Mode = $fileMode; Bytes = $utf8.GetBytes($control) })
    if ($Spec.ConfFiles) {
        $controlEntries.Add(@{ Name = './conffiles'; Type = 'File'; Mode = $fileMode; Bytes = $utf8.GetBytes((($Spec.ConfFiles | ForEach-Object { "$_`n" }) -join '')) })
    }
    $controlEntries.Add(@{ Name = './md5sums'; Type = 'File'; Mode = $fileMode; Bytes = $utf8.GetBytes($md5.ToString()) })
    foreach ($script in $Spec.Scripts) {
        $controlEntries.Add(@{ Name = "./$script"; Type = 'File'; Mode = $dirMode; Bytes = (ConvertTo-LfBytes "$releases\linux\$script") })
    }

    New-ArArchive $Spec.DebPath @(
        @{ Name = 'debian-binary'; Bytes = [Text.Encoding]::ASCII.GetBytes("2.0`n") }
        @{ Name = 'control.tar.gz'; Bytes = (New-TarGz $controlEntries.ToArray()) }
        @{ Name = 'data.tar.gz'; Bytes = (New-TarGz $entries.ToArray()) }
    )
}

function New-ServerDeb([string]$PublishDir, [string]$DebArch, [string]$DebPath) {
    New-Deb @{
        Package = 'parallel-server'; DebArch = $DebArch; DebPath = $DebPath
        PublishDir = $PublishDir; AppDir = '/opt/parallel-server'; Executables = @('Parallel.Server')
        Links = @(@{ Path = 'usr/bin/parallel-server'; Target = '/opt/parallel-server/Parallel.Server' })
        Extras = @(
            @{ Path = 'etc/default/parallel-server'; Bytes = (ConvertTo-LfBytes "$releases\linux\parallel-server.default") }
            @{ Path = 'usr/lib/systemd/system/parallel-server.service'; Bytes = (ConvertTo-LfBytes "$releases\linux\parallel-server.service") }
        )
        ConfFiles = @('/etc/default/parallel-server')
        Scripts = @('postinst', 'prerm', 'postrm')
        Fields = @"
Depends: libc6 (>= 2.27), libgcc-s1 | libgcc1, libstdc++6
Section: net
Priority: optional
"@
        Description = @"
Parallel video meeting server
 Self-hosted conference server for the Parallel video meeting apps
 (Windows, Linux and Android clients). Clients connect over TCP, port 5050
 by default. Installs the systemd service parallel-server, which starts
 automatically; options are in /etc/default/parallel-server.
"@
    }
}

function New-ClientDeb([string]$PublishDir, [string]$DebArch, [string]$DebPath) {
    New-Deb @{
        Package = 'parallel-client'; DebArch = $DebArch; DebPath = $DebPath
        PublishDir = $PublishDir; AppDir = '/opt/parallel-client'; Executables = @('Parallel.Client', 'createdump')
        Links = @(@{ Path = 'usr/bin/parallel-client'; Target = '/opt/parallel-client/Parallel.Client' })
        Extras = @(
            @{ Path = 'usr/share/applications/parallel-client.desktop'; Bytes = (ConvertTo-LfBytes "$releases\linux\parallel-client.desktop") }
            @{ Path = 'usr/share/icons/hicolor/scalable/apps/parallel-client.svg'; Bytes = (ConvertTo-LfBytes "$root\source\Parallel.Client\Resources\AppIcon\appicon.svg") }
        )
        # GUI (X11 or XWayland, fonts), audio (PulseAudio/PipeWire), camera and Wayland screen cast (GStreamer).
        Fields = @"
Depends: libc6 (>= 2.35), libgcc-s1, libstdc++6, libx11-6, libice6, libsm6, libxext6, libxrandr2, libxfixes3, libfontconfig1, libpulse0, libgstreamer1.0-0, libgstreamer-plugins-base1.0-0, gstreamer1.0-plugins-base, gstreamer1.0-plugins-good, gstreamer1.0-pipewire
Recommends: xdg-desktop-portal, pulseaudio-utils, xdg-utils
Section: video
Priority: optional
"@
        Description = @"
Parallel video meetings
 Desktop client for the self-hosted Parallel video meeting server: screen
 sharing at native resolution, camera, microphone, chat and meeting
 recording. Joins the same meetings as the Windows and Android apps.
 On Wayland, screen sharing asks through the system's sharing dialog.
"@
    }
}
# ---------------------------------------------------------------- packaging
Write-Host 'Packaging'
# Replace the previous packages (any version); readme.md, this script and windows\, linux\, android\ stay.
Get-ChildItem $releases -File | Where-Object { $_.Extension -in '.exe', '.deb', '.apk' -or $_.Name -eq 'SHA256SUMS.txt' } |
    Remove-Item -Force
Add-Type -AssemblyName System.IO.Compression.FileSystem

$packages = [Collections.Generic.List[string]]::new()
foreach ($arch in $windowsArchs) {
    $clientSetup = Join-Path $releases "parallel-windows-client-$Version-$arch.exe"
    New-Installer -PublishDir "$stage\client-win-$arch" -SetupPath $clientSetup -Product @{
        Name = 'Parallel'; Id = 'Parallel.Client'; Folder = 'Parallel'; Exe = 'Parallel.Client.exe'; Arch = $arch
        Version = $Version; Description = 'Parallel video meetings'; Firewall = $false
    }
    $serverSetup = Join-Path $releases "parallel-windows-server-$Version-$arch.exe"
    New-Installer -PublishDir "$stage\server-win-$arch" -SetupPath $serverSetup -Product @{
        Name = 'Parallel Server'; Id = 'Parallel.Server'; Folder = 'Parallel Server'; Exe = 'Parallel.Server.exe'; Arch = $arch
        Version = $Version; Description = 'Parallel meeting server'; Firewall = $true
    }
    $packages.Add($clientSetup); $packages.Add($serverSetup)
}

foreach ($linux in $linuxArchs) {
    $clientDeb = Join-Path $releases "parallel-linux-client-$Version-$($linux.Deb).deb"
    New-ClientDeb -PublishDir "$stage\client-$($linux.Rid)" -DebArch $linux.Deb -DebPath $clientDeb
    $serverDeb = Join-Path $releases "parallel-linux-server-$Version-$($linux.Deb).deb"
    New-ServerDeb -PublishDir "$stage\server-$($linux.Rid)" -DebArch $linux.Deb -DebPath $serverDeb
    $packages.Add($clientDeb); $packages.Add($serverDeb)
}

$apk = Join-Path $releases "parallel-android-client-$Version.apk"
Copy-Item (Get-ChildItem "$stage\client-android" -Filter '*-Signed.apk' | Select-Object -First 1).FullName $apk
$packages.Add($apk)

# ---------------------------------------------------------------- checksums
$sums = $packages | ForEach-Object { "$((Get-FileHash $_ -Algorithm SHA256).Hash.ToLowerInvariant())  $(Split-Path -Leaf $_)" }
[IO.File]::WriteAllText("$releases\SHA256SUMS.txt", ($sums -join "`n") + "`n")

Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "`nDone:" -ForegroundColor Green
$packages | ForEach-Object { '  {0,-46} {1,8:N1} MB' -f (Split-Path -Leaf $_), ((Get-Item $_).Length / 1MB) }
