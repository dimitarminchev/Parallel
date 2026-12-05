# Parallel Windows installer. Runs from the self-extracting Setup.exe's temporary folder.
# Per-user install: no administrator rights needed (except the optional firewall rule for the server).
# -Quiet (Setup.exe /Q): no dialogs and no app start; the firewall rule is added only when already elevated.
param([switch]$Quiet)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.IO.Compression.FileSystem

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$p = Import-PowerShellDataFile (Join-Path $here 'product.psd1')
$target = Join-Path $env:LOCALAPPDATA "Programs\$($p.Folder)"
$exe = Join-Path $target $p.Exe

function Show-Message([string]$text, [string]$icon = 'Information', [string]$buttons = 'OK') {
    if ($Quiet) {
        if ($icon -eq 'Error') { [Console]::Error.WriteLine($text) }
        return 'No'
    }
    [System.Windows.Forms.MessageBox]::Show($text, "$($p.Name) Setup", $buttons, $icon)
}

try {
    # Setup.exe is a 32-bit stub, so ask for the machine's native architecture, not this process's.
    $native = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
    if ($p.Arch -eq 'arm64' -and $native -ne 'ARM64') {
        Show-Message "This is the ARM64 version of $($p.Name), but this PC has an $native processor.`n`nDownload the x64 Setup instead." 'Error'
        exit 1
    }

    # Close a running copy so its files can be replaced.
    Get-Process -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($target, [StringComparison]::OrdinalIgnoreCase) } |
        Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500

    if (Test-Path $target) { Remove-Item $target -Recurse -Force }
    New-Item -ItemType Directory -Force $target | Out-Null
    [System.IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $here 'app.zip'), $target)
    Copy-Item (Join-Path $here 'uninstall.ps1'), (Join-Path $here 'product.psd1') $target

    # Start menu and desktop shortcuts.
    $shell = New-Object -ComObject WScript.Shell
    foreach ($folder in 'Programs', 'Desktop') {
        $link = $shell.CreateShortcut((Join-Path ([Environment]::GetFolderPath($folder)) "$($p.Name).lnk"))
        $link.TargetPath = $exe
        $link.WorkingDirectory = $target
        $link.IconLocation = "$exe,0"
        $link.Description = $p.Description
        $link.Save()
    }

    # Entry in Settings > Apps (Add or remove programs), with an uninstaller.
    $key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$($p.Id)"
    New-Item $key -Force | Out-Null
    $values = @{
        DisplayName     = $p.Name
        DisplayVersion  = $p.Version
        Publisher       = 'Parallel'
        InstallLocation = $target
        DisplayIcon     = "$exe,0"
        UninstallString = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$target\uninstall.ps1`""
    }
    foreach ($name in $values.Keys) { Set-ItemProperty $key $name $values[$name] }
    $sizeKb = [int]((Get-ChildItem $target -Recurse -File | Measure-Object Length -Sum).Sum / 1KB)
    Set-ItemProperty $key EstimatedSize $sizeKb -Type DWord
    Set-ItemProperty $key NoModify 1 -Type DWord
    Set-ItemProperty $key NoRepair 1 -Type DWord

    # Server only: let other computers and phones reach it through Windows Firewall.
    if ($p.Firewall) {
        $elevated = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrators')
        $answer = if ($Quiet) { if ($elevated) { 'Yes' } else { 'No' } } else {
            Show-Message ("Allow other computers and phones on your network to connect to $($p.Name)?`n`n" +
                "This adds a Windows Firewall rule for the server and needs administrator approval.") 'Question' 'YesNo'
        }
        if ($answer -eq 'Yes') {
            $rule = "Remove-NetFirewallRule -DisplayName '$($p.Name)' -ErrorAction SilentlyContinue; " +
                    "New-NetFirewallRule -DisplayName '$($p.Name)' -Direction Inbound -Action Allow -Protocol TCP -Program '$exe' -Profile Any | Out-Null"
            try {
                if ($elevated) { Invoke-Expression $rule }
                else { Start-Process powershell.exe -Verb RunAs -Wait -WindowStyle Hidden -ArgumentList '-NoProfile', '-Command', $rule }
            } catch {
                Show-Message "The firewall rule was not added. Windows will ask for permission the first time the server starts." 'Warning'
            }
        }
    }

    if ((Show-Message "$($p.Name) $($p.Version) is installed.`n`nStart it now?" 'Information' 'YesNo') -eq 'Yes') {
        Start-Process $exe -WorkingDirectory $target
    }
}
catch {
    Show-Message "Installation failed:`n`n$($_.Exception.Message)" 'Error'
    exit 1
}
