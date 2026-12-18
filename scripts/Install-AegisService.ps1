[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })]
    [string]$ExecutablePath
)

$ErrorActionPreference = "Stop"
$serviceName = "AegisProtection"
$displayName = "Aegis Protection Service"
$description = "Local application protection and process-event monitoring for Aegis."

$resolvedPath = (Resolve-Path -LiteralPath $ExecutablePath).Path
if ([IO.Path]::GetExtension($resolvedPath) -ne ".exe") {
    throw "ExecutablePath must point to Aegis.Service.exe."
}
if ([IO.Path]::GetFileName($resolvedPath) -ne "Aegis.Service.exe") {
    throw "Expected the published service executable named Aegis.Service.exe."
}

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this script from an elevated PowerShell session (Run as administrator)."
}

$quotedPath = '"' + $resolvedPath + '"'
$existing = Get-Service -Name $serviceName -ErrorAction SilentlyContinue

if ($null -eq $existing) {
    & sc.exe create $serviceName "binPath= $quotedPath" "start= delayed-auto" "DisplayName= $displayName"
    if ($LASTEXITCODE -ne 0) { throw "sc.exe create failed with exit code $LASTEXITCODE." }
}
else {
    if ($existing.Status -ne "Stopped") {
        Stop-Service -Name $serviceName -Force
        (Get-Service -Name $serviceName).WaitForStatus("Stopped", [TimeSpan]::FromSeconds(30))
    }

    & sc.exe config $serviceName "binPath= $quotedPath" "start= delayed-auto" "DisplayName= $displayName"
    if ($LASTEXITCODE -ne 0) { throw "sc.exe config failed with exit code $LASTEXITCODE." }
}

& sc.exe description $serviceName $description
if ($LASTEXITCODE -ne 0) { throw "Could not set the service description." }

# Restart after an unexpected service failure: 5 s, then 15 s, then 60 s.
& sc.exe failure $serviceName "reset= 86400" "actions= restart/5000/restart/15000/restart/60000"
if ($LASTEXITCODE -ne 0) { throw "Could not configure service recovery actions." }

Set-Service -Name $serviceName -StartupType Automatic
Start-Service -Name $serviceName
(Get-Service -Name $serviceName).WaitForStatus("Running", [TimeSpan]::FromSeconds(30))

Write-Host "$displayName installed and running." -ForegroundColor Green
Write-Host "Executable: $resolvedPath"
