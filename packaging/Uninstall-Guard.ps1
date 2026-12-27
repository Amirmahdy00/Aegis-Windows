<#
.SYNOPSIS
    Active-window and cooldown uninstall guard for Aegis-Windows Lite.

.DESCRIPTION
    Checks metadata-only Aegis-Windows Lite state files across the current user profile,
    ProgramData, and C:\Users\*\AppData\Local\AegisWindowsLite (so elevation does not
    miss the daily user's state):
      - heartbeat.json      (fresh active heartbeat within MaxHeartbeatAgeSeconds)
      - config.json         (any enabled schedule window active right now, incl. optional StartDate/EndDate)
      - tamper-guard.json   (active lock or pending cooldown change that has not elapsed)
      - tamper-state.json   (legacy/alternate tamper guard state filename)

    Fails closed (exit 1) if any existing state file cannot be read or parsed.
    Returns exit 0 ONLY when no active schedule, heartbeat, lock, or corrupt state file exists.

    REALISTIC BOUNDARY: This is user-mode self-accountability friction, NOT
    administrator-proof protection. A local Administrator can bypass it via
    -ForceAdminOverride, Safe Mode, or manual deletion.
#>
[CmdletBinding()]
param(
    [string[]]$StateDirs = @(),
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

function Get-PropValue {
    param(
        $Object,
        [string[]]$Names
    )
    if ($null -eq $Object) {
        return $null
    }
    foreach ($name in $Names) {
        $prop = $Object.PSObject.Properties | Where-Object { $_.Name -ieq $name } | Select-Object -First 1
        if ($null -ne $prop) {
            return $prop.Value
        }
    }
    return $null
}

function ConvertTo-DayOfWeekSet {
    param($RawDays)
    $set = [System.Collections.Generic.HashSet[System.DayOfWeek]]::new()
    if ($null -eq $RawDays) {
        return $set
    }
    foreach ($d in $RawDays) {
        if ($d -is [int] -or $d -is [long] -or ($d -is [string] -and $d -match '^\d+$')) {
            $intVal = [int]$d
            if ($intVal -ge 0 -and $intVal -le 6) {
                [void]$set.Add([System.DayOfWeek]$intVal)
            }
        } elseif ($d -is [string]) {
            $trimmed = $d.Trim()
            if (-not [string]::IsNullOrWhiteSpace($trimmed)) {
                try {
                    # Use 3-arg Enum::Parse + IsDefined for Windows PowerShell 5.1 (.NET Framework 4.x) compatibility.
                    $parsed = [System.DayOfWeek][System.Enum]::Parse([System.DayOfWeek], $trimmed, $true)
                    if ([System.Enum]::IsDefined([System.DayOfWeek], $parsed)) {
                        [void]$set.Add($parsed)
                    }
                }
                catch {
                    # Ignore unrecognized day name strings; an empty set skips the window.
                }
            }
        }
    }
    return $set
}

function ConvertTo-DateTimeOffsetUtc {
    param($Value)
    if ($Value -is [DateTimeOffset]) {
        return $Value.ToUniversalTime()
    }
    if ($Value -is [DateTime]) {
        if ($Value.Kind -eq [DateTimeKind]::Unspecified) {
            return ([DateTimeOffset]::new([DateTime]::SpecifyKind($Value, [DateTimeKind]::Utc))).ToUniversalTime()
        }
        return ([DateTimeOffset]::new($Value)).ToUniversalTime()
    }
    $raw = [string]$Value
    if ([string]::IsNullOrWhiteSpace($raw)) {
        throw "Timestamp value is empty."
    }
    return [DateTimeOffset]::Parse(
        $raw.Trim(),
        [System.Globalization.CultureInfo]::InvariantCulture,
        [System.Globalization.DateTimeStyles]::RoundtripKind
    ).ToUniversalTime()
}

function Test-ScheduleWindowActiveNow {
    param(
        $Window,
        [DateTimeOffset]$NowUtc
    )

    $enabledVal = Get-PropValue -Object $Window -Names @("Enabled", "enabled")
    if ($enabledVal -ne $true) {
        return $false
    }

    $startRaw = [string](Get-PropValue -Object $Window -Names @("StartLocal", "startLocal"))
    $endRaw = [string](Get-PropValue -Object $Window -Names @("EndLocal", "endLocal"))
    if ([string]::IsNullOrWhiteSpace($startRaw) -or [string]::IsNullOrWhiteSpace($endRaw)) {
        return $false
    }

    $startTime = [TimeSpan]::Zero
    $endTime = [TimeSpan]::Zero
    if (-not [TimeSpan]::TryParse($startRaw.Trim(), [System.Globalization.CultureInfo]::InvariantCulture, [ref]$startTime)) {
        throw "Invalid StartLocal '$startRaw' in schedule window."
    }
    if (-not [TimeSpan]::TryParse($endRaw.Trim(), [System.Globalization.CultureInfo]::InvariantCulture, [ref]$endTime)) {
        throw "Invalid EndLocal '$endRaw' in schedule window."
    }
    if ($startTime -eq $endTime) {
        return $false
    }

    $daysRaw = Get-PropValue -Object $Window -Names @("DaysOfWeek", "daysOfWeek")
    $days = ConvertTo-DayOfWeekSet -RawDays $daysRaw
    if ($days.Count -eq 0) {
        return $false
    }

    $tzId = [string](Get-PropValue -Object $Window -Names @("TimeZoneId", "timeZoneId"))
    $tz = [TimeZoneInfo]::Local
    if (-not [string]::IsNullOrWhiteSpace($tzId)) {
        try {
            $tz = [TimeZoneInfo]::FindSystemTimeZoneById($tzId.Trim())
        }
        catch {
            if ($tzId.Trim() -ieq "UTC") {
                $tz = [TimeZoneInfo]::Utc
            } else {
                throw "Unknown TimeZoneId '$tzId' in schedule window."
            }
        }
    }

    $startDateRaw = [string](Get-PropValue -Object $Window -Names @("StartDate", "startDate"))
    $endDateRaw = [string](Get-PropValue -Object $Window -Names @("EndDate", "endDate"))
    $hasStartDate = -not [string]::IsNullOrWhiteSpace($startDateRaw)
    $hasEndDate = -not [string]::IsNullOrWhiteSpace($endDateRaw)
    $startDate = [DateTime]::MinValue
    $endDate = [DateTime]::MaxValue

    if ($hasStartDate) {
        $startDate = [DateTime]::ParseExact($startDateRaw.Trim(), "yyyy-MM-dd", [System.Globalization.CultureInfo]::InvariantCulture).Date
    }
    if ($hasEndDate) {
        $endDate = [DateTime]::ParseExact($endDateRaw.Trim(), "yyyy-MM-dd", [System.Globalization.CultureInfo]::InvariantCulture).Date
    }

    $localNow = [TimeZoneInfo]::ConvertTime($NowUtc, $tz).DateTime

    foreach ($offset in @(-1, 0, 1)) {
        $anchorDate = $localNow.Date.AddDays($offset)
        if ($hasStartDate -and $anchorDate -lt $startDate) { continue }
        if ($hasEndDate -and $anchorDate -gt $endDate) { continue }
        if (-not $days.Contains($anchorDate.DayOfWeek)) { continue }

        $startDt = $anchorDate.Add($startTime)
        $endDt = if ($endTime -gt $startTime) { $anchorDate.Add($endTime) } else { $anchorDate.AddDays(1).Add($endTime) }

        if ($localNow -ge $startDt -and $localNow -lt $endDt) {
            return $true
        }
    }

    return $false
}

function Get-CandidateStateDirs {
    if ($StateDirs -and $StateDirs.Count -gt 0) {
        return $StateDirs | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique
    }

    $dirs = [System.Collections.Generic.List[string]]::new()
    if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        $dirs.Add((Join-Path $env:LOCALAPPDATA "AegisWindowsLite"))
    }
    if (-not [string]::IsNullOrWhiteSpace($env:ProgramData)) {
        $dirs.Add((Join-Path $env:ProgramData "AegisWindowsLite"))
    }

    $usersRoot = "C:\Users"
    if (Test-Path -LiteralPath $usersRoot) {
        try {
            $profiles = Get-ChildItem -LiteralPath $usersRoot -Directory -ErrorAction SilentlyContinue
            foreach ($profile in $profiles) {
                $candidate = Join-Path $profile.FullName "AppData\Local\AegisWindowsLite"
                if (Test-Path -LiteralPath $candidate) {
                    $dirs.Add($candidate)
                }
            }
        }
        catch {
            # Ignore enumeration errors on restricted system profiles.
        }
    }

    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $unique = [System.Collections.Generic.List[string]]::new()
    foreach ($d in $dirs) {
        if ($seen.Add($d)) {
            $unique.Add($d)
        }
    }
    return $unique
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
$candidateDirs = Get-CandidateStateDirs

foreach ($dir in $candidateDirs) {
    if (-not (Test-Path -LiteralPath $dir)) {
        continue
    }

    # 1. Check heartbeat.json (both PascalCase and camelCase)
    $hbPath = Join-Path $dir "heartbeat.json"
    if (Test-Path -LiteralPath $hbPath) {
        try {
            $raw = Get-Content -LiteralPath $hbPath -Raw -ErrorAction Stop
            if (-not [string]::IsNullOrWhiteSpace($raw)) {
                $hb = $raw | ConvertFrom-Json -ErrorAction Stop
                $schedActive = Get-PropValue -Object $hb -Names @("ScheduleActive", "scheduleActive")
                $lastRaw = Get-PropValue -Object $hb -Names @("LastHeartbeatUtc", "lastHeartbeatUtc")
                if ($schedActive -eq $true -and $null -ne $lastRaw -and -not [string]::IsNullOrWhiteSpace([string]$lastRaw)) {
                    $lastUtc = ConvertTo-DateTimeOffsetUtc -Value $lastRaw
                    $ageSeconds = ($nowUtc - $lastUtc).TotalSeconds
                    if ($ageSeconds -le $MaxHeartbeatAgeSeconds) {
                        $winId = [string](Get-PropValue -Object $hb -Names @("ActiveWindowId", "activeWindowId"))
                        $windowLabel = if (-not [string]::IsNullOrWhiteSpace($winId)) { $winId } else { "active" }
                        Write-Host "UNINSTALL BLOCKED: Fresh heartbeat shows active window '$windowLabel' ($([Math]::Round($ageSeconds, 1))s ago) in '$hbPath'."
                        exit 1
                    }
                }
            }
        }
        catch {
            Write-Host "UNINSTALL BLOCKED: Heartbeat file '$hbPath' exists but could not be verified (fail-closed): $($_.Exception.Message)"
            exit 1
        }
    }

    # 2. Check config.json for any currently active enabled schedule window
    $cfgPath = Join-Path $dir "config.json"
    if (Test-Path -LiteralPath $cfgPath) {
        try {
            $raw = Get-Content -LiteralPath $cfgPath -Raw -ErrorAction Stop
            if (-not [string]::IsNullOrWhiteSpace($raw)) {
                $cfg = $raw | ConvertFrom-Json -ErrorAction Stop
                $windows = Get-PropValue -Object $cfg -Names @("ScheduleWindows", "scheduleWindows")
                if ($null -ne $windows) {
                    foreach ($w in $windows) {
                        if (Test-ScheduleWindowActiveNow -Window $w -NowUtc $nowUtc) {
                            $wId = [string](Get-PropValue -Object $w -Names @("WindowId", "windowId"))
                            $wLabel = if (-not [string]::IsNullOrWhiteSpace($wId)) { $wId } else { "scheduled" }
                            Write-Host "UNINSTALL BLOCKED: Schedule window '$wLabel' in '$cfgPath' is currently active."
                            exit 1
                        }
                    }
                }
            }
        }
        catch {
            Write-Host "UNINSTALL BLOCKED: Config file '$cfgPath' exists but could not be verified (fail-closed): $($_.Exception.Message)"
            exit 1
        }
    }

    # 3. Check tamper-guard.json (and tamper-state.json) for active locks or pending cooldowns
    foreach ($tamperFile in @("tamper-guard.json", "tamper-state.json")) {
        $tamperPath = Join-Path $dir $tamperFile
        if (-not (Test-Path -LiteralPath $tamperPath)) {
            continue
        }
        try {
            $raw = Get-Content -LiteralPath $tamperPath -Raw -ErrorAction Stop
            if (-not [string]::IsNullOrWhiteSpace($raw)) {
                $state = $raw | ConvertFrom-Json -ErrorAction Stop
                $isLocked = Get-PropValue -Object $state -Names @("Locked", "locked")
                if ($isLocked -eq $true) {
                    Write-Host "UNINSTALL BLOCKED: Tamper guard state in '$tamperPath' is locked."
                    exit 1
                }

                $pending = Get-PropValue -Object $state -Names @("PendingChanges", "pendingChanges")
                if ($null -ne $pending) {
                    foreach ($item in $pending) {
                        $appliesRaw = Get-PropValue -Object $item -Names @("AppliesAtUtc", "appliesAtUtc")
                        if ($null -ne $appliesRaw -and -not [string]::IsNullOrWhiteSpace([string]$appliesRaw)) {
                            $appliesAt = ConvertTo-DateTimeOffsetUtc -Value $appliesRaw
                            if ($nowUtc -lt $appliesAt) {
                                $action = [string](Get-PropValue -Object $item -Names @("Action", "action"))
                                Write-Host "UNINSTALL BLOCKED: Pending cooldown change '$action' in '$tamperPath' has not elapsed yet (eligible at $($appliesAt.ToString('O')))."
                                exit 1
                            }
                        }
                    }
                }
            }
        }
        catch {
            Write-Host "UNINSTALL BLOCKED: Tamper guard file '$tamperPath' exists but could not be verified (fail-closed): $($_.Exception.Message)"
            exit 1
        }
    }
}

Write-Host "No active enforcement window, lock, or corrupt guard state detected. Uninstall allowed."
exit 0
