[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$serviceName = "AegisProtection"

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this one-time legacy cleanup from an elevated PowerShell session."
}

$oldRunKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run"
Remove-ItemProperty -Path $oldRunKey -Name "AegisActivityAgent" -ErrorAction SilentlyContinue

Get-Process -Name "Aegis.ActivityAgent" -ErrorAction SilentlyContinue |
    Stop-Process -Force -ErrorAction SilentlyContinue

$service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($null -ne $service) {
    if ($service.Status -ne "Stopped") {
        Stop-Service -Name $serviceName -Force
        (Get-Service -Name $serviceName).WaitForStatus("Stopped", [TimeSpan]::FromSeconds(30))
    }

    & sc.exe delete $serviceName
    if ($LASTEXITCODE -ne 0) {
        throw "Could not remove the legacy Aegis Windows service (exit code $LASTEXITCODE)."
    }
}

$legacyInstallRoot = Join-Path $env:ProgramFiles "Aegis"
if (Test-Path -LiteralPath $legacyInstallRoot) {
    Remove-Item -LiteralPath $legacyInstallRoot -Recurse -Force
}

Write-Host "Legacy Aegis Windows service and Program Files installation removed." -ForegroundColor Green
Write-Host "User settings under %LOCALAPPDATA%\Aegis were preserved."
