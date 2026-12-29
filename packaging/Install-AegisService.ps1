<#
.SYNOPSIS
  Administrator helper to install/remove Aegis.WatchdogService and apply
  standard NTFS ACL hardening for Aegis-Windows Lite (lite branch).

.DESCRIPTION
  Configures Aegis.WatchdogService.exe as an automatic Windows Service using New-Service
  (safe with spaces and quoted arguments), standard SCM failure recovery (sc.exe failure),
  and optional read/execute-only NTFS ACLs for Standard Users on the install and policy
  directories. Writes timestamped logs to C:\ProgramData\AegisWindowsLite\install.log
  and exits non-zero on any failure.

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
$LogFile = "C:\ProgramData\AegisWindowsLite\install.log"

function Write-InstallLog {
    param([string]$Message)
    $timestamp = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ")
    $line = "[$timestamp] $Message"
    Write-Host $line
    try {
        $logDir = Split-Path -Parent $LogFile
        if (-not [string]::IsNullOrWhiteSpace($logDir) -and -not (Test-Path -LiteralPath $logDir)) {
            New-Item -ItemType Directory -Path $logDir -Force | Out-Null
        }
        Add-Content -LiteralPath $LogFile -Value $line -Encoding UTF8 -ErrorAction Stop
    }
    catch {
        # Best-effort file logging; still continue so caller receives exit code.
    }
}

function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw "This script must be run from an elevated Administrator PowerShell prompt."
    }
}

try {
    Write-InstallLog "=== Install-AegisService.ps1 started (Uninstall=$Uninstall, ApplyHardenedAcls=$ApplyHardenedAcls) ==="
    Assert-Administrator
    Write-InstallLog "Administrator privilege check passed."

    if ($Uninstall) {
        Write-InstallLog "Stopping and removing service '$ServiceName'..."
        $existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
        if ($existing) {
            if ($existing.Status -ne "Stopped") {
                Write-InstallLog "Stopping service '$ServiceName' (current status: $($existing.Status))..."
                Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
                Start-Sleep -Seconds 2
            }
            $deleteOutput = & sc.exe delete $ServiceName 2>&1
            Write-InstallLog "sc.exe delete exit=$LASTEXITCODE output=$($deleteOutput -join ' ')"
            Write-InstallLog "Service '$ServiceName' removed."
        } else {
            Write-InstallLog "Service '$ServiceName' is not installed; nothing to remove."
        }
        Write-InstallLog "=== Install-AegisService.ps1 completed (Uninstall) ==="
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
        $HeartbeatPath = Join-Path $env:LOCALAPPDATA "AegisWindowsLite\heartbeat.json"
    } else {
        $HeartbeatPath = [System.IO.Path]::GetFullPath($HeartbeatPath)
    }

    Write-InstallLog "Resolved paths: ServiceName='$ServiceName', InstallDir='$InstallDir', PolicyDir='$PolicyDir', BinaryPath='$BinaryPath', AgentExecutablePath='$AgentExecutablePath', HeartbeatPath='$HeartbeatPath'"

    if (-not (Test-Path -LiteralPath $BinaryPath)) {
        throw "Watchdog service binary not found at '$BinaryPath'. Build/publish src/WatchdogService/Aegis.WatchdogService.csproj first or pass -BinaryPath."
    }

    $serviceDescription = "Transparent watchdog service for Aegis-Windows (lite). Relaunches the desktop monitor during active schedule windows using bounded backoff."
    $binPathName = "`"$BinaryPath`" --agent-exe `"$AgentExecutablePath`" --heartbeat `"$HeartbeatPath`" --poll-seconds $PollSeconds --timeout-seconds $TimeoutSeconds"

    $existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($existing) {
        Write-InstallLog "Existing service '$ServiceName' found (status: $($existing.Status)). Removing before recreation..."
        if ($existing.Status -ne "Stopped") {
            Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 2
        }
        $deleteOutput = & sc.exe delete $ServiceName 2>&1
        Write-InstallLog "sc.exe delete exit=$LASTEXITCODE output=$($deleteOutput -join ' ')"
        for ($i = 0; $i -lt 20; $i++) {
            if (-not (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue)) {
                break
            }
            Start-Sleep -Milliseconds 250
        }
    }

    Write-InstallLog "Creating service '$ServiceName' via New-Service with BinaryPathName: $binPathName"
    New-Service `
        -Name $ServiceName `
        -BinaryPathName $binPathName `
        -DisplayName "Aegis-Windows Lite Watchdog" `
        -Description $serviceDescription `
        -StartupType Automatic | Out-Null
    Write-InstallLog "New-Service succeeded for '$ServiceName'."

    # Standard Windows Service Recovery: restart after 5s, 15s, then 60s (reset counter after 24h)
    $failureOutput = & sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/15000/restart/60000 2>&1
    Write-InstallLog "sc.exe failure exit=$LASTEXITCODE output=$($failureOutput -join ' ')"
    if ($LASTEXITCODE -ne 0) {
        throw "sc.exe failure failed with exit code $LASTEXITCODE"
    }

    $flagOutput = & sc.exe failureflag $ServiceName 1 2>&1
    Write-InstallLog "sc.exe failureflag exit=$LASTEXITCODE output=$($flagOutput -join ' ')"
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
            Write-InstallLog "Applying hardened NTFS ACLs on '$dir' (SYSTEM/Admins Full, Users Read & Execute)..."
            $inhOut = & icacls.exe $dir /inheritance:r 2>&1
            Write-InstallLog "icacls /inheritance:r '$dir' exit=$LASTEXITCODE output=$($inhOut -join ' ')"
            if ($LASTEXITCODE -ne 0) {
                throw "icacls.exe /inheritance:r failed on '$dir' with exit code $LASTEXITCODE"
            }

            $grantOut = & icacls.exe $dir /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-32-545:(OI)(CI)RX" 2>&1
            Write-InstallLog "icacls /grant:r '$dir' exit=$LASTEXITCODE output=$($grantOut -join ' ')"
            if ($LASTEXITCODE -ne 0) {
                throw "icacls.exe /grant:r failed on '$dir' with exit code $LASTEXITCODE"
            }
        }
        Write-InstallLog "Hardened ACLs applied to '$InstallDir' and '$PolicyDir'."
        Write-InstallLog "Per-user heartbeat path '$HeartbeatPath' was intentionally left unrestricted so the desktop monitor can write to it."
    }

    Write-InstallLog "Starting service '$ServiceName'..."
    Start-Service -Name $ServiceName
    Start-Sleep -Milliseconds 500
    $svc = Get-Service -Name $ServiceName -ErrorAction Stop
    Write-InstallLog "Service '$ServiceName' status after start: $($svc.Status)."
    Write-InstallLog "=== Install-AegisService.ps1 succeeded ==="
    exit 0
}
catch {
    Write-InstallLog "ERROR: $($_.Exception.ToString())"
    exit 1
}
