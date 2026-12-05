# Parallel uninstaller: started from Settings > Apps. Lives in the install folder. -Quiet: no dialogs.
param([switch]$Quiet)
Add-Type -AssemblyName System.Windows.Forms
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$p = Import-PowerShellDataFile (Join-Path $here 'product.psd1')

if (-not $Quiet -and [System.Windows.Forms.MessageBox]::Show("Remove $($p.Name) from this computer?", $p.Name, 'YesNo', 'Question') -ne 'Yes') { exit }

Get-Process -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($here, [StringComparison]::OrdinalIgnoreCase) } |
    Stop-Process -Force -ErrorAction SilentlyContinue

foreach ($folder in 'Programs', 'Desktop') {
    Remove-Item (Join-Path ([Environment]::GetFolderPath($folder)) "$($p.Name).lnk") -ErrorAction SilentlyContinue
}
Remove-Item "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$($p.Id)" -Recurse -ErrorAction SilentlyContinue

if ($p.Firewall -and (Get-NetFirewallRule -DisplayName $p.Name -ErrorAction SilentlyContinue)) {
    try {
        Start-Process powershell.exe -Verb RunAs -Wait -WindowStyle Hidden -ArgumentList '-NoProfile', '-Command',
            "Remove-NetFirewallRule -DisplayName '$($p.Name)'"
    } catch { }
}

# This script is inside the folder being deleted, so remove the folder after it exits.
Start-Process cmd.exe -WindowStyle Hidden -ArgumentList "/c timeout /t 2 /nobreak >nul & rmdir /s /q `"$here`""
if (-not $Quiet) { [System.Windows.Forms.MessageBox]::Show("$($p.Name) was removed. Your recordings were kept.", $p.Name, 'OK', 'Information') | Out-Null }
