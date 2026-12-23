param(
    [switch]$SelfContained = $false,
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
Copy-Item "README.md", "SECURITY.md", "docs\local-model-setup.md" -Destination (Join-Path $OutputDir "docs") -Force

Write-Host "Publish complete. No model weights or system services were included."
