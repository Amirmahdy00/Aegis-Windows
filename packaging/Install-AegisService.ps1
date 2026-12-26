<#
.SYNOPSIS
  Optional Administrator helper to install/remove Aegis.WatchdogService and apply
  standard NTFS ACL hardening for Aegis-Windows (lite branch).

.DESCRIPTION
  Configures Aegis.WatchdogService.exe as an automatic Windows Service with standard
  SCM failure recovery (sc.exe failure) and optional read/execute-only NTFS ACLs for
  Standard Users on the install and policy directories.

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
    [string]$InstallDir = "$env:ProgramFiles\AegisWindows",
    [string]$PolicyDir = "$env:ProgramData\AegisWindows",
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
    sc.exe stop $ServiceName | Out-Null
    Start-Sleep -Seconds 2
    sc.exe delete $ServiceName
    Write-Host "Service removed. Re-verify ACLs/files manually if removing install directories."
    exit 0
}

if ([string]::IsNullOrWhiteSpace($BinaryPath)) {
    $BinaryPath = Join-Path $InstallDir "Aegis.WatchdogService.exe"
}
if ([string]::IsNullOrWhiteSpace($AgentExecutablePath)) {
    $AgentExecutablePath = Join-Path $InstallDir "Aegis.DesktopGui.exe"
}
if ([string]::IsNullOrWhiteSpace($HeartbeatPath)) {
    $HeartbeatPath = Join-Path $PolicyDir "heartbeat.json"
}

if (-not (Test-Path $BinaryPath)) {
    throw "Watchdog service binary not found at '$BinaryPath'. Build/publish src/WatchdogService/Aegis.WatchdogService.csproj first or pass -BinaryPath."
}

$binArg = "`"$BinaryPath`" --agent-exe `"$AgentExecutablePath`" --heartbeat `"$HeartbeatPath`" --poll-seconds $PollSeconds --timeout-seconds $TimeoutSeconds"

Write-Host "Creating/updating service '$ServiceName'..."
sc.exe query $ServiceName *> $null
if ($LASTEXITCODE -eq 0) {
    sc.exe stop $ServiceName *> $null
    Start-Sleep -Seconds 1
    sc.exe config $ServiceName binPath= $binArg start= auto DisplayName= "Aegis-Windows Lite Watchdog"
} else {
    sc.exe create $ServiceName binPath= $binArg start= auto DisplayName= "Aegis-Windows Lite Watchdog"
}

# Standard Windows Service Recovery: restart after 5s, 15s, then 60s (reset counter after 24h)
sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/15000/restart/60000
sc.exe failureflag $ServiceName 1
sc.exe description $ServiceName "Transparent watchdog service for Aegis-Windows (lite). Relaunches the desktop monitor during active schedule windows using bounded backoff."

if ($ApplyHardenedAcls) {
    foreach ($dir in @($InstallDir, $PolicyDir)) {
        if (-not (Test-Path $dir)) {
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
        }
        Write-Host "Applying hardened NTFS ACLs on '$dir' (SYSTEM/Admins Full, Users Read & Execute)..."
        icacls.exe $dir /inheritance:r | Out-Null
        icacls.exe $dir /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-32-545:(OI)(CI)RX" | Out-Null
    }
    Write-Host "Note: Standard Users cannot modify '$InstallDir' or '$PolicyDir'."
    Write-Host "Make sure the desktop monitor writes heartbeat.json to '$HeartbeatPath' (or pass -HeartbeatPath to match the user profile path)."
}

Write-Host "Starting service '$ServiceName'..."
sc.exe start $ServiceName
Write-Host "Done. Note: A local Administrator or Safe Mode can always stop or remove this service."
