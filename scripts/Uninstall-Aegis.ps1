[CmdletBinding()]
param(
    [Parameter(Mandatory = $false)]
    [switch]$RemoveModel,

    [Parameter(Mandatory = $false)]
    [switch]$RemoveUserData
)

$ErrorActionPreference = "Stop"

# Remove per-user startup entry.
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
if (Test-Path -LiteralPath $runKey) {
    Remove-ItemProperty -Path $runKey -Name "AegisActivityAgent" -ErrorAction SilentlyContinue
}

# Remove per-user Apps & Features / Uninstall entry.
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\AegisWindows"
if (Test-Path -LiteralPath $uninstallKey) {
    Remove-Item -LiteralPath $uninstallKey -Recurse -Force -ErrorAction SilentlyContinue
}

# Stop running Aegis processes gracefully first, then force if still alive.
foreach ($processName in @("Aegis.ActivityAgent", "Aegis.UI")) {
    $running = @(Get-Process -Name $processName -ErrorAction SilentlyContinue)
    foreach ($proc in $running) {
        $null = $proc.CloseMainWindow()
        Wait-Process -InputObject $proc -Timeout 3 -ErrorAction SilentlyContinue
        if (-not $proc.HasExited) {
            Stop-Process -InputObject $proc -Force -ErrorAction SilentlyContinue
        }
    }
}

# Remove installed binaries and Start Menu shortcut.
$installRoot = Join-Path $env:LOCALAPPDATA "Programs\Aegis"
if (Test-Path -LiteralPath $installRoot) {
    Remove-Item -LiteralPath $installRoot -Recurse -Force
}

$startMenuFolder = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\Aegis"
if (Test-Path -LiteralPath $startMenuFolder) {
    Remove-Item -LiteralPath $startMenuFolder -Recurse -Force
}

# Handle local model and user data according to explicit flags.
$dataRoot = Join-Path $env:LOCALAPPDATA "Aegis"
$modelDirectory = Join-Path $dataRoot "models"
$modelFile = Join-Path $modelDirectory "nsfw_image_detection.onnx"

if ($RemoveUserData) {
    if (Test-Path -LiteralPath $dataRoot) {
        Remove-Item -LiteralPath $dataRoot -Recurse -Force
    }
    Write-Host "Aegis application files, startup entry, local model, and user data were removed." -ForegroundColor Yellow
}
elseif ($RemoveModel) {
    if (Test-Path -LiteralPath $modelFile -PathType Leaf) {
        Remove-Item -LiteralPath $modelFile -Force
    }
    if ((Test-Path -LiteralPath $modelDirectory -PathType Container) -and
        -not (Get-ChildItem -LiteralPath $modelDirectory -Force | Select-Object -First 1)) {
        Remove-Item -LiteralPath $modelDirectory -Force
    }
    Write-Host "Aegis application files, startup entry, and local model file were removed." -ForegroundColor Yellow
    Write-Host "Local settings and action logs were preserved under $dataRoot."
}
else {
    Write-Host "Aegis application files and automatic startup entry were removed." -ForegroundColor Yellow
    Write-Host "Local settings, action log, and model file (if installed) were preserved under $dataRoot."
    Write-Host "Use -RemoveModel or -RemoveUserData to delete them as well."
}