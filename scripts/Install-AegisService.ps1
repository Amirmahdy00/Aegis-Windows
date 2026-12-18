[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Container })]
    [string]$PublishRoot
)

$ErrorActionPreference = "Stop"
$serviceName = "AegisProtection"
$displayName = "Aegis Protection Service"
$description = "Local application protection and process-event monitoring for Aegis."

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this script from an elevated PowerShell session (Run as administrator)."
}

$sourceRoot = (Resolve-Path -LiteralPath $PublishRoot).Path
$serviceSource = Join-Path $sourceRoot "Aegis.Service"
$uiSource = Join-Path $sourceRoot "Aegis.UI"
$agentSource = Join-Path $sourceRoot "Aegis.ActivityAgent"

$requiredSources = @(
    (Join-Path $serviceSource "Aegis.Service.exe"),
    (Join-Path $uiSource "Aegis.UI.exe"),
    (Join-Path $agentSource "Aegis.ActivityAgent.exe")
)
foreach ($file in $requiredSources) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
        throw "Publish output is incomplete. Missing: $file"
    }
}

$installRoot = Join-Path $env:ProgramFiles "Aegis"
$serviceDirectory = Join-Path $installRoot "Service"
$uiDirectory = Join-Path $installRoot "UI"
$agentDirectory = Join-Path $installRoot "ActivityAgent"

$existing = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($null -ne $existing -and $existing.Status -ne "Stopped") {
    Stop-Service -Name $serviceName -Force
    (Get-Service -Name $serviceName).WaitForStatus("Stopped", [TimeSpan]::FromSeconds(30))
}

Get-Process -Name "Aegis.ActivityAgent" -ErrorAction SilentlyContinue |
    Stop-Process -Force -ErrorAction SilentlyContinue

foreach ($directory in @($serviceDirectory, $uiDirectory, $agentDirectory)) {
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
}

Copy-Item -Path (Join-Path $serviceSource "*") -Destination $serviceDirectory -Recurse -Force
Copy-Item -Path (Join-Path $uiSource "*") -Destination $uiDirectory -Recurse -Force
Copy-Item -Path (Join-Path $agentSource "*") -Destination $agentDirectory -Recurse -Force

$serviceExecutable = Join-Path $serviceDirectory "Aegis.Service.exe"
$agentExecutable = Join-Path $agentDirectory "Aegis.ActivityAgent.exe"

if ($null -eq $existing) {
    & sc.exe create $serviceName "binPath= `"$serviceExecutable`"" "start= delayed-auto" "DisplayName= $displayName"
    if ($LASTEXITCODE -ne 0) { throw "sc.exe create failed with exit code $LASTEXITCODE." }
}
else {
    & sc.exe config $serviceName "binPath= `"$serviceExecutable`"" "start= delayed-auto" "DisplayName= $displayName"
    if ($LASTEXITCODE -ne 0) { throw "sc.exe config failed with exit code $LASTEXITCODE." }
}

& sc.exe description $serviceName $description
if ($LASTEXITCODE -ne 0) { throw "Could not set the service description." }

# Restart after an unexpected service failure: 5 s, then 15 s, then 60 s.
& sc.exe failure $serviceName "reset= 86400" "actions= restart/5000/restart/15000/restart/60000"
if ($LASTEXITCODE -ne 0) { throw "Could not configure service recovery actions." }

# Start the per-user agent at each user's interactive logon. It runs unelevated.
$runKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run"
New-Item -Path $runKey -Force | Out-Null
New-ItemProperty -Path $runKey -Name "AegisActivityAgent" -PropertyType String -Value "`"$agentExecutable`"" -Force | Out-Null

Start-Service -Name $serviceName
(Get-Service -Name $serviceName).WaitForStatus("Running", [TimeSpan]::FromSeconds(30))

Write-Host "$displayName installed and running." -ForegroundColor Green
Write-Host "Service: $serviceExecutable"
Write-Host "User-session agent starts at the next Windows sign-in: $agentExecutable"
Write-Host "Application UI: $(Join-Path $uiDirectory 'Aegis.UI.exe')"
