param(
    [switch]$SelfContained = $false,
    [bool]$BundleModel = $true,
    [string]$OutputDir = "artifacts\win-x64"
)

$ErrorActionPreference = "Stop"

$publishArgs = @(
    "publish", "src\DesktopGui\Aegis.DesktopGui.csproj",
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", $(if ($SelfContained) { "true" } else { "false" }),
    "-o", $OutputDir
)

Write-Host "Publishing Aegis.DesktopGui to $OutputDir..."
dotnet @publishArgs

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
Copy-Item "config\model-manifest.falconsai-uint8.json" -Destination (Join-Path $OutputDir "config\model-manifest.falconsai-uint8.json") -Force
Copy-Item "README.md", "SECURITY.md", "docs\local-model-setup.md", "docs\model-card.md", "third_party\NOTICES.md" -Destination (Join-Path $OutputDir "docs") -Force

if ($BundleModel) {
    $modelsOut = Join-Path $OutputDir "models"
    Write-Host "Bundling Falconsai ONNX UINT8/QUInt8 model into $modelsOut (SHA-256 pinned, relative manifest path)..."
    & (Join-Path $PSScriptRoot "download-model.ps1") -OutputDir $modelsOut -Approve -UseRelativeModelPath
}

Write-Host "Publish complete. No system services were installed."
