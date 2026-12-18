[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"

$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
Remove-ItemProperty -Path $runKey -Name "AegisActivityAgent" -ErrorAction SilentlyContinue

Get-Process -Name "Aegis.ActivityAgent" -ErrorAction SilentlyContinue |
    Stop-Process -Force -ErrorAction SilentlyContinue

$installRoot = Join-Path $env:LOCALAPPDATA "Programs\Aegis"
if (Test-Path -LiteralPath $installRoot) {
    Remove-Item -LiteralPath $installRoot -Recurse -Force
}

$startMenuFolder = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\Aegis"
if (Test-Path -LiteralPath $startMenuFolder) {
    Remove-Item -LiteralPath $startMenuFolder -Recurse -Force
}

Write-Host "Aegis application files and automatic startup entry removed." -ForegroundColor Yellow
Write-Host "Local protection settings were preserved under %LOCALAPPDATA%\Aegis."
