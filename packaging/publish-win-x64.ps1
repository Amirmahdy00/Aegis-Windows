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

New-Item -ItemType Directory -Force -Path (Join-Path $OutputDir "config") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $OutputDir "docs") | Out-Null

Copy-Item "config\defaults.json" -Destination (Join-Path $OutputDir "config\defaults.json") -Force
Copy-Item "README.md", "SECURITY.md", "docs\local-model-setup.md", "docs\model-card.md", "third_party\NOTICES.md" -Destination (Join-Path $OutputDir "docs") -Force

if ($BundleModel) {
    $modelsOut = Join-Path $OutputDir "models"
    Write-Host "Bundling Falconsai ONNX INT8 model into $modelsOut (SHA-256 pinned, relative manifest path)..."
    & (Join-Path $PSScriptRoot "download-model.ps1") -OutputDir $modelsOut -Approve -UseRelativeModelPath
}

Write-Host "Publish complete. No system services were installed."
