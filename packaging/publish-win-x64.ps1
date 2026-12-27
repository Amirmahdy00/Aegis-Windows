param(
    [switch]$SelfContained = $false,
    [bool]$BundleModel = $true,
    [string]$OutputDir = "artifacts\win-x64-lite"
)

$ErrorActionPreference = "Stop"

$publishArgs = @(
    "publish",
    "src\DesktopGui\Aegis.DesktopGui.csproj",
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", ($SelfContained.IsPresent.ToString().ToLowerInvariant()),
    "-o", $OutputDir
)

Write-Host "Publishing Aegis.DesktopGui (Lite) to $OutputDir..."
dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed for Aegis.DesktopGui with exit code $LASTEXITCODE."
}

# Verify Aegis.DesktopGui.exe is present in the published output for Inno Setup packaging.
$guiExe = Join-Path $OutputDir "Aegis.DesktopGui.exe"
if (-not (Test-Path $guiExe)) {
    throw "Aegis.DesktopGui.exe was not found in published output ($OutputDir)."
}
Write-Host "Verified Aegis.DesktopGui.exe in published output."

$watchdogPublishArgs = @(
    "publish",
    "src\WatchdogService\Aegis.WatchdogService.csproj",
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", ($SelfContained.IsPresent.ToString().ToLowerInvariant()),
    "-o", $OutputDir
)

Write-Host "Publishing Aegis.WatchdogService (Lite) to $OutputDir..."
dotnet @watchdogPublishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed for Aegis.WatchdogService with exit code $LASTEXITCODE."
}

# Verify Aegis.WatchdogService.exe is present in the published output for Inno Setup packaging.
$watchdogExe = Join-Path $OutputDir "Aegis.WatchdogService.exe"
if (-not (Test-Path $watchdogExe)) {
    throw "Aegis.WatchdogService.exe was not found in published output ($OutputDir)."
}
Write-Host "Verified Aegis.WatchdogService.exe in published output."

# Verify native ONNX Runtime library is present in the published output.
$ortRoot = Join-Path $OutputDir "onnxruntime.dll"
$ortRuntimes = Join-Path $OutputDir "runtimes\win-x64\native\onnxruntime.dll"
if (-not (Test-Path $ortRoot) -and -not (Test-Path $ortRuntimes)) {
    throw "Native onnxruntime.dll was not found in published output ($OutputDir). Check Microsoft.ML.OnnxRuntime package restore."
}
Write-Host "Verified native onnxruntime.dll in published output."

New-Item -ItemType Directory -Force -Path (Join-Path $OutputDir "config") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $OutputDir "docs") | Out-Null

Copy-Item "config\defaults.json" -Destination (Join-Path $OutputDir "config\defaults.json") -Force
Copy-Item "config\model-manifest.nudenet-320n-lite.json" -Destination (Join-Path $OutputDir "config\model-manifest.nudenet-320n-lite.json") -Force
Copy-Item "README.md", "SECURITY.md", "docs\local-model-setup.md", "docs\model-card.md", "third_party\NOTICES.md" -Destination (Join-Path $OutputDir "docs\") -Force

if ($BundleModel) {
    $modelsOut = Join-Path $OutputDir "models"
    Write-Host "Bundling NudeNet v3 320n.onnx model into $modelsOut (SHA-256 pinned, relative manifest path)..."
    & (Join-Path $PSScriptRoot "download-model.ps1") -OutputDir $modelsOut -Approve -UseRelativeModelPath
}

Write-Host "Lite publish complete. No system services were installed."
