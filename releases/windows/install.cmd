@echo off
rem Started by Setup.exe after it extracts its files to a temporary folder.
powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "%~dp0install.ps1" %*
