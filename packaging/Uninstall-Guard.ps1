<#
.SYNOPSIS
    Active-window uninstall guard for Aegis-Windows Lite.

.DESCRIPTION
    Checks the metadata-only heartbeat marker written by Aegis-Windows Lite.
    If an enforcement window is currently active, returns exit code 1 to prevent
    accidental uninstallation.

    REALISTIC BOUNDARY: This is user-mode self-accountability friction, NOT
    administrator-proof protection. A local Administrator can bypass it via
    -ForceAdminOverride, Safe Mode, or manual deletion.

.PARAMETER HeartbeatPaths
    Optional explicit paths to check for heartbeat.json.

.PARAMETER MaxHeartbeatAgeSeconds
    Maximum age (seconds) for a heartbeat to be treated as active (default: 60).

.PARAMETER CheckOnly
    Report status and exit with 0 (uninstall allowed) or 1 (blocked).

.PARAMETER ForceAdminOverride
    Allow an elevated Administrator to override the active-window block for recovery.
#>
[CmdletBinding()]
param(
    [string[]]$HeartbeatPaths = @(
        (Join-Path (Join-Path $env:LOCALAPPDATA "AegisWindowsLite") "heartbeat.json"),
        (Join-Path (Join-Path $env:ProgramData "AegisWindowsLite") "heartbeat.json")
    ),
    [int]$MaxHeartbeatAgeSeconds = 60,
    [switch]$CheckOnly,
    [switch]$ForceAdminOverride
)

$ErrorActionPreference = "Stop"

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if ($ForceAdminOverride) {
    if (-not (Test-IsAdministrator)) {
        Write-Error "ForceAdminOverride requires an elevated Administrator session."
        exit 2
    }
    Write-Host "Administrator recovery override accepted. Uninstall allowed."
    exit 0
}

$nowUtc = [DateTimeOffset]::UtcNow
foreach ($path in $HeartbeatPaths) {
    if ([string]::IsNullOrWhiteSpace($path) -or -not (Test-Path -Path $path)) {
        continue
    }

    try {
        $raw = Get-Content -Path $path -Raw -ErrorAction Stop
        if ([string]::IsNullOrWhiteSpace($raw)) {
            continue
        }
        $hb = $raw | ConvertFrom-Json -ErrorAction Stop
        $lastUtc = [DateTimeOffset]::Parse($hb.lastHeartbeatUtc)
        $ageSeconds = ($nowUtc - $lastUtc).TotalSeconds

        if ($hb.scheduleActive -eq $true -and $ageSeconds -le $MaxHeartbeatAgeSeconds) {
            $windowLabel = if ($hb.activeWindowId) { $hb.activeWindowId } else { "active" }
            Write-Host "UNINSTALL BLOCKED: Enforcement window '$windowLabel' is currently active (last heartbeat $([Math]::Round($ageSeconds, 1))s ago)."
            Write-Host "Wait until the window ends, or run as an Administrator with -ForceAdminOverride for recovery."
            exit 1
        }
    }
    catch {
        # Fail closed on unreadable/corrupt active marker when present.
        Write-Host "UNINSTALL BLOCKED: Heartbeat marker '$path' exists but could not be verified (fail-closed)."
        exit 1
    }
}

Write-Host "No active enforcement window detected. Uninstall allowed."
exit 0
