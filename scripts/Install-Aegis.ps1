[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Container })]
    [string]$PublishRoot,

    [Parameter(Mandatory = $false)]
    [string]$ModelPath = "",

    [Parameter(Mandatory = $false)]
    [string]$Version = "0.1.0-dev",

    [Parameter(Mandatory = $false)]
    [switch]$NoStart
)

$ErrorActionPreference = "Stop"

$sourceRoot = (Resolve-Path -LiteralPath $PublishRoot).Path
$uiSource = Join-Path $sourceRoot "Aegis.UI"
$agentSource = Join-Path $sourceRoot "Aegis.ActivityAgent"

$requiredFiles = @(
    (Join-Path $uiSource "Aegis.UI.exe"),
    (Join-Path $agentSource "Aegis.ActivityAgent.exe")
)
foreach ($file in $requiredFiles) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
        throw "Publish output is incomplete. Missing: $file"
    }
}

$installRoot = Join-Path $env:LOCALAPPDATA "Programs\Aegis"
$uiDirectory = Join-Path $installRoot "UI"
$agentDirectory = Join-Path $installRoot "ActivityAgent"
$uiExecutable = Join-Path $uiDirectory "Aegis.UI.exe"
$agentExecutable = Join-Path $agentDirectory "Aegis.ActivityAgent.exe"

$dataRoot = Join-Path $env:LOCALAPPDATA "Aegis"
$modelDirectory = Join-Path $dataRoot "models"
$targetModelPath = Join-Path $modelDirectory "nsfw_image_detection.onnx"

# Validate optional local ONNX model before modifying existing installation.
$hasModelToInstall = -not [string]::IsNullOrWhiteSpace($ModelPath)
if ($hasModelToInstall) {
    if (-not (Test-Path -LiteralPath $ModelPath -PathType Leaf)) {
        throw "Local model file was not found: $ModelPath"
    }
    if ([System.IO.Path]::GetExtension($ModelPath).ToLowerInvariant() -ne ".onnx") {
        throw "Local model file must have the .onnx extension: $ModelPath"
    }
}

# Stop running Aegis processes cleanly so upgraded binaries can be replaced.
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

New-Item -ItemType Directory -Path $uiDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $agentDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $dataRoot -Force | Out-Null

Copy-Item -Path (Join-Path $uiSource "*") -Destination $uiDirectory -Recurse -Force
Copy-Item -Path (Join-Path $agentSource "*") -Destination $agentDirectory -Recurse -Force

# Copy the uninstaller alongside the installed app so uninstall works without the repo.
$uninstallSource = Join-Path $PSScriptRoot "Uninstall-Aegis.ps1"
$uninstallTarget = Join-Path $installRoot "Uninstall-Aegis.ps1"
if (Test-Path -LiteralPath $uninstallSource -PathType Leaf) {
    Copy-Item -LiteralPath $uninstallSource -Destination $uninstallTarget -Force
}

# Install or preserve the offline ONNX model file. Aegis never downloads models.
if ($hasModelToInstall) {
    New-Item -ItemType Directory -Path $modelDirectory -Force | Out-Null
    $tempModelPath = $targetModelPath + ".tmp"
    Copy-Item -LiteralPath $ModelPath -Destination $tempModelPath -Force
    Move-Item -LiteralPath $tempModelPath -Destination $targetModelPath -Force
    $modelStatus = "Installed ($targetModelPath)"
}
elseif (Test-Path -LiteralPath $targetModelPath -PathType Leaf) {
    $modelStatus = "Existing model preserved ($targetModelPath)"
}
else {
    $modelStatus = "Not installed yet (expected at $targetModelPath)"
}

# Per-user automatic startup (unelevated, no Windows Service required).
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
New-Item -Path $runKey -Force | Out-Null
New-ItemProperty -Path $runKey -Name "AegisActivityAgent" -PropertyType String -Value ('"' + $agentExecutable + '"') -Force | Out-Null

# Per-user Apps & Features / Uninstall entry (no administrator rights required).
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\AegisWindows"
New-Item -Path $uninstallKey -Force | Out-Null
New-ItemProperty -Path $uninstallKey -Name "DisplayName" -PropertyType String -Value "Aegis Windows" -Force | Out-Null
New-ItemProperty -Path $uninstallKey -Name "DisplayVersion" -PropertyType String -Value $Version -Force | Out-Null
New-ItemProperty -Path $uninstallKey -Name "Publisher" -PropertyType String -Value "Aegis Windows" -Force | Out-Null
New-ItemProperty -Path $uninstallKey -Name "InstallLocation" -PropertyType String -Value $installRoot -Force | Out-Null
New-ItemProperty -Path $uninstallKey -Name "DisplayIcon" -PropertyType String -Value $uiExecutable -Force | Out-Null
New-ItemProperty -Path $uninstallKey -Name "NoModify" -PropertyType DWord -Value 1 -Force | Out-Null
New-ItemProperty -Path $uninstallKey -Name "NoRepair" -PropertyType DWord -Value 1 -Force | Out-Null
if (Test-Path -LiteralPath $uninstallTarget -PathType Leaf) {
    $uninstallCommand = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File "' + $uninstallTarget + '"'
    New-ItemProperty -Path $uninstallKey -Name "UninstallString" -PropertyType String -Value $uninstallCommand -Force | Out-Null
}

# Start Menu shortcut.
$startMenuFolder = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\Aegis"
New-Item -ItemType Directory -Path $startMenuFolder -Force | Out-Null
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut((Join-Path $startMenuFolder "Aegis.lnk"))
$shortcut.TargetPath = $uiExecutable
$shortcut.WorkingDirectory = $uiDirectory
$shortcut.Description = "Aegis selected-application local content protection"
$shortcut.Save()

if (-not $NoStart) {
    Start-Process -FilePath $agentExecutable
}

Write-Host "Aegis installed for the current Windows user." -ForegroundColor Green
Write-Host "Application: $uiExecutable"
Write-Host "Background monitor: $agentExecutable"
Write-Host "Settings: $(Join-Path $dataRoot 'settings.json')"
Write-Host "Action log: $(Join-Path $dataRoot 'actions-log.json')"
Write-Host "Local AI model: $modelStatus"
if ($NoStart) {
    Write-Host "Activity Agent was not started (-NoStart). It will start at next sign-in."
}
else {
    Write-Host "Activity Agent started and is registered to run at next sign-in."
}