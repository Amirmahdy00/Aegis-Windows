[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$serviceName = "AegisProtection"

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this script from an elevated PowerShell session (Run as administrator)."
}

$service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($null -eq $service) {
    Write-Host "Aegis Protection Service is not installed."
    exit 0
}

if ($service.Status -ne "Stopped") {
    Stop-Service -Name $serviceName -Force
    (Get-Service -Name $serviceName).WaitForStatus("Stopped", [TimeSpan]::FromSeconds(30))
}

& sc.exe delete $serviceName
if ($LASTEXITCODE -ne 0) { throw "sc.exe delete failed with exit code $LASTEXITCODE." }

Write-Host "Aegis Protection Service removed. Application settings under ProgramData are preserved." -ForegroundColor Yellow
