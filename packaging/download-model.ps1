param(
    [string]$OutputDir = (Join-Path (Join-Path $env:LOCALAPPDATA "AegisWindowsLite") "models"),
    [switch]$Approve,
    [switch]$UseRelativeModelPath,
    [switch]$UpdateConfig
)

$ErrorActionPreference = "Stop"

# Lightweight Yahoo Open-NSFW ONNX model (~22.7 MiB / 23,792,792 bytes).
# Weights license: BSD-2-Clause (Yahoo Inc., 2016); packaging repo license: MIT.
# Pinned to verified commit 835f53e93d178e4f4434700073306602d318ffac.
$modelUrl = "https://raw.githubusercontent.com/Robinbinu/yahoo-open-nsfw-onnx/835f53e93d178e4f4434700073306602d318ffac/src/yahoo_open_nsfw_onnx/open_nsfw.onnx"
$baseDir = Join-Path $env:LOCALAPPDATA "AegisWindowsLite"
$modelFileName = "open_nsfw.onnx"
$modelFile = Join-Path $OutputDir $modelFileName
$manifestFile = Join-Path $OutputDir "model-manifest.json"
$configFile = Join-Path $baseDir "config.json"

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

Write-Host "Downloading Yahoo Open-NSFW ONNX Lite (~22.7 MiB, BSD-2-Clause weights) to $modelFile..."
Invoke-WebRequest -Uri $modelUrl -OutFile $modelFile -UseBasicParsing

$fileInfo = Get-Item -Path $modelFile
if ($fileInfo.Length -lt 1000000) {
    throw "Downloaded model file is unexpectedly small ($($fileInfo.Length) bytes): $modelFile"
}

$hash = (Get-FileHash -Path $modelFile -Algorithm SHA256).Hash
Write-Host "Computed SHA-256: $hash ($($fileInfo.Length) bytes)"

$isApproved = $false
if ($Approve) {
    $isApproved = $true
} else {
    $answer = Read-Host "Approve and pin this model for local offline inference? (y/N)"
    if ($answer -match '^[Yy]$') {
        $isApproved = $true
    }
}

$manifestModelPath = if ($UseRelativeModelPath) { $modelFileName } else { $modelFile }

$manifest = [ordered]@{
    modelPath            = $manifestModelPath
    expectedSha256       = $hash
    inputWidth           = 224
    inputHeight          = 224
    labels               = @("sfw", "nsfw")
    license              = "BSD-2-Clause (model weights, Yahoo Inc. 2016); MIT (ONNX packaging)"
    provenance           = "Yahoo Open-NSFW (yahoo/open_nsfw) via bhky/opennsfw2 Keras port, ONNX export from Robinbinu/yahoo-open-nsfw-onnx (commit 835f53e93d178e4f4434700073306602d318ffac)"
    isApproved           = $isApproved
    normalization        = "CaffeBgrMean"
    layout               = "Nhwc"
    applySoftmax         = $false
    positiveLabelIndex   = 1
    downloadUrl          = $modelUrl
    resizeBeforeCropSize = 256
}

# Write UTF-8 WITHOUT BOM so System.Text.Json works cleanly across Windows PowerShell 5.1 and pwsh 7+.
$utf8NoBom = New-Object System.Text.UTF8Encoding $false
$manifestJson = $manifest | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText($manifestFile, $manifestJson, $utf8NoBom)
Write-Host "Wrote manifest (UTF-8 no BOM): $manifestFile (modelPath=$manifestModelPath, isApproved=$isApproved)"

if ($UpdateConfig -and (Test-Path $configFile)) {
    $cfg = Get-Content -Path $configFile -Raw | ConvertFrom-Json
    $cfg | Add-Member -NotePropertyName ModelManifestPath -NotePropertyValue $manifestFile -Force
    $cfgJson = $cfg | ConvertTo-Json -Depth 6
    [System.IO.File]::WriteAllText($configFile, $cfgJson, $utf8NoBom)
    Write-Host "Updated ModelManifestPath in $configFile"
}
