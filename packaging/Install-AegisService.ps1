<#
.SYNOPSIS
    Optional Administrator helper to configure standard Windows Service recovery
    and hardened NTFS ACLs for Aegis-Windows Lite.

.DESCRIPTION
    This script uses ONLY standard Windows OS mechanisms (sc.exe and icacls.exe).
    It does NOT install kernel drivers, stealth hooks, or malware-like persistence.
    A local Administrator can always reverse these settings.

    Best real-world setup:
      1. Install and run this script from a dedicated Administrator account.
      2. Use a Standard User account for daily work so OS ACLs prevent stopping
         the service, modifying binaries/policy files, or changing the system clock.

.PARAMETER ServiceName
    Windows Service name to register/harden (default: AegisWindowsLitePolicy).

.PARAMETER InstallDir
    Protected installation directory (default: C:\Program Files\Aegis-Windows Lite).

.PARAMETER PolicyDir
    Protected policy/config directory (default: C:\ProgramData\AegisWindowsLite).

.PARAMETER BinaryPath
    Full path to the service executable (required when installing the service).

.PARAMETER ApplyHardenedAcls
    Apply read/execute-only NTFS ACLs for Standard Users on InstallDir and PolicyDir.

.PARAMETER Uninstall
    Remove the Windows Service (requires Administrator).
#>
[CmdletBinding()]
param(
    [string]$ServiceName = "AegisWindowsLitePolicy",
    [string]$InstallDir = (Join-Path $env:ProgramFiles "Aegis-Windows Lite"),
    [string]$PolicyDir = (Join-Path $env:ProgramData "AegisWindowsLite"),
    [string]$BinaryPath = "",
    [switch]$ApplyHardenedAcls,
    [switch]$Uninstall
)

$ErrorActionPreference = "Stop"

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-IsAdministrator)) {
    throw "This script must be run from an elevated Administrator PowerShell session."
}

if ($Uninstall) {
    Write-Host "Stopping and removing Windows service '$ServiceName'..."
    sc.exe stop $ServiceName | Out-Null
    Start-Sleep -Seconds 2
    sc.exe delete $ServiceName
    Write-Host "Service '$ServiceName' removed (if it existed)."
    exit 0
}

if (-not [string]::IsNullOrWhiteSpace($BinaryPath)) {
    if (-not (Test-Path -Path $BinaryPath)) {
        throw "BinaryPath does not exist: $BinaryPath"
    }

    Write-Host "Registering Windows service '$ServiceName'..."
    $binQuoted = "`"$BinaryPath`""
    sc.exe create $ServiceName binPath= $binQuoted start= auto DisplayName= "Aegis-Windows Lite Policy Service"
    if ($LASTEXITCODE -ne 0) {
        throw "sc.exe create failed with exit code $LASTEXITCODE"
    }

    # Standard Windows Service Recovery: restart after 5s, 15s, 60s; reset failure count after 24h.
    sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/15000/restart/60000
    sc.exe failureflag $ServiceName 1
    sc.exe description $ServiceName "Aegis-Windows Lite policy-state control plane (no stealth, no kernel drivers)."

    Write-Host "Starting service '$ServiceName'..."
    sc.exe start $ServiceName
} else {
    Write-Host "No -BinaryPath provided; skipping service registration."
}

if ($ApplyHardenedAcls) {
    Write-Host "Applying strict NTFS ACLs (Read/Execute only for Standard Users)..."

    foreach ($dir in @($InstallDir, $PolicyDir)) {
        New-Item -ItemType Directory -Force -Path $dir | Out-Null

        # Disable inheritance, remove inherited ACEs, and grant:
        #   SYSTEM         -> Full Control
        #   Administrators -> Full Control
        #   Users          -> Read & Execute only
        icacls.exe $dir /inheritance:r /grant:r `
            "*S-1-5-18:(OI)(CI)F" `
            "*S-1-5-32-544:(OI)(CI)F" `
            "*S-1-5-32-545:(OI)(CI)RX"

        if ($LASTEXITCODE -ne 0) {
            throw "icacls.exe failed on '$dir' with exit code $LASTEXITCODE"
        }
        Write-Host "Hardened ACL applied to: $dir"
    }
}

Write-Host "Done. Remember: OS ACLs protect against Standard Users, NOT a local Administrator."
