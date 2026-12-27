<#
.SYNOPSIS
  Optional Administrator helper to install/remove Aegis.WatchdogService and apply
  standard NTFS ACL hardening for Aegis-Windows Lite (lite branch).

.DESCRIPTION
  Configures Aegis.WatchdogService.exe as an automatic Windows Service using New-Service
  (safe with spaces and quoted arguments), standard SCM failure recovery (sc.exe failure),
  and optional read/execute-only NTFS ACLs for Standard Users on the install and policy
  directories.

  Best real-world setup:
    1. Install once with a dedicated Administrator account.
    2. Use Windows daily under a Standard User account.

  Honest boundary:
    A local Administrator, Safe Mode boot, or physical access can always stop or remove
    this service. No kernel drivers or stealth mechanisms are used.
#>
[CmdletBinding()]
param(
    [string]$ServiceName = "AegisWindowsLiteWatchdog",
    [string]$InstallDir = "",
    [string]$PolicyDir = (Join-Path $env:ProgramData "AegisWindowsLite"),
    [string]$BinaryPath = "",
    [string]$AgentExecutablePath = "",
    [string]$HeartbeatPath = "",
    [int]$PollSeconds = 5,
    [int]$TimeoutSeconds = 15,
    [switch]$ApplyHardenedAcls,
    [switch]$Uninstall
)

$ErrorActionPreference = "Stop"

function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw "This script must be run from an elevated Administrator PowerShell prompt."
    }
}

Assert-Administrator

if ($Uninstall) {
    Write-Host "Stopping and removing service '$ServiceName'..."
    $existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($existing) {
        if ($existing.Status -ne "Stopped") {
            Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 2
        }
        sc.exe delete $ServiceName | Out-Null
        Write-Host "Service '$ServiceName' removed."
    } else {
        Write-Host "Service '$ServiceName' is not installed."
    }
    exit 0
}

$defaultInstallDir = Join-Path $env:ProgramFiles "Aegis-Windows Lite"

if (-not [string]::IsNullOrWhiteSpace($BinaryPath)) {
    $BinaryPath = [System.IO.Path]::GetFullPath($BinaryPath)
    if (-not $PSBoundParameters.ContainsKey("InstallDir") -or [string]::IsNullOrWhiteSpace($InstallDir)) {
        $InstallDir = Split-Path -Parent $BinaryPath
    }
}

if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = $defaultInstallDir
}
$InstallDir = [System.IO.Path]::GetFullPath($InstallDir)

if ([string]::IsNullOrWhiteSpace($BinaryPath)) {
    $BinaryPath = Join-Path $InstallDir "Aegis.WatchdogService.exe"
}
if ([string]::IsNullOrWhiteSpace($AgentExecutablePath)) {
    $AgentExecutablePath = Join-Path $InstallDir "Aegis.DesktopGui.exe"
} else {
    $AgentExecutablePath = [System.IO.Path]::GetFullPath($AgentExecutablePath)
}

if ([string]::IsNullOrWhiteSpace($HeartbeatPath)) {
    $HeartbeatPath = Join-Path $PolicyDir "heartbeat.json"
} else {
    $HeartbeatPath = [System.IO.Path]::GetFullPath($HeartbeatPath)
}

if (-not (Test-Path -LiteralPath $BinaryPath)) {
    throw "Watchdog service binary not found at '$BinaryPath'. Build/publish src/WatchdogService/Aegis.WatchdogService.csproj first or pass -BinaryPath."
}

$serviceDescription = "Transparent watchdog service for Aegis-Windows (lite). Relaunches the desktop monitor during active schedule windows using bounded backoff."
$binPathName = "`"$BinaryPath`" --agent-exe `"$AgentExecutablePath`" --heartbeat `"$HeartbeatPath`" --poll-seconds $PollSeconds --timeout-seconds $TimeoutSeconds"

Write-Host "Creating/updating service '$ServiceName'..."
$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
    if ($existing.Status -ne "Stopped") {
        Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
    }
    sc.exe delete $ServiceName | Out-Null
    # Wait briefly for SCM to finish deleting the existing service entry before recreating.
    for ($i = 0; $i -lt 20; $i++) {
        if (-not (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue)) {
            break
        }
        Start-Sleep -Milliseconds 250
    }
}

New-Service `
    -Name $ServiceName `
    -BinaryPathName $binPathName `
    -DisplayName "Aegis-Windows Lite Watchdog" `
    -Description $serviceDescription `
    -StartupType Automatic | Out-Null

# Standard Windows Service Recovery: restart after 5s, 15s, then 60s (reset counter after 24h)
sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null
if ($LASTEXITCODE -ne 0) {
    throw "sc.exe failure failed with exit code $LASTEXITCODE"
}
sc.exe failureflag $ServiceName 1 | Out-Null
if ($LASTEXITCODE -ne 0) {
    throw "sc.exe failureflag failed with exit code $LASTEXITCODE"
}

if ($ApplyHardenedAcls) {
    foreach ($dir in @($InstallDir, $PolicyDir)) {
        if ([string]::IsNullOrWhiteSpace($dir)) {
            continue
        }
        if (-not (Test-Path -LiteralPath $dir)) {
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
        }
        Write-Host "Applying hardened NTFS ACLs on '$dir' (SYSTEM/Admins Full, Users Read & Execute)..."
        icacls.exe $dir /inheritance:r | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "icacls.exe /inheritance:r failed on '$dir' with exit code $LASTEXITCODE"
        }
        icacls.exe $dir /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-32-545:(OI)(CI)RX" | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "icacls.exe /grant:r failed on '$dir' with exit code $LASTEXITCODE"
        }
    }
    Write-Host "Note: Standard Users cannot modify '$InstallDir' or '$PolicyDir'."
    Write-Host "Per-user heartbeat path '$HeartbeatPath' was not restricted so the desktop monitor can write to it."
}

Write-Host "Starting service '$ServiceName'..."
Start-Service -Name $ServiceName
Write-Host "Done. Note: A local Administrator or Safe Mode can always stop or remove this service."
