param(
    [string]$OutputDir = (Join-Path (Join-Path $env:LOCALAPPDATA "AegisWindows") "models"),
    [switch]$Approve,
    [switch]$UseRelativeModelPath,
    [switch]$UpdateConfig
)

$ErrorActionPreference = "Stop"

# Use QUInt8 (model_uint8.onnx) instead of signed INT8 (model_int8.onnx) to avoid
# ONNX Runtime 1.19.2 CPU NotImplemented error for ConvInteger(10).
$modelUrl = "https://huggingface.co/onnx-community/nsfw_image_detection-ONNX/resolve/main/onnx/model_uint8.onnx"
$baseDir = Join-Path $env:LOCALAPPDATA "AegisWindows"
$modelFileName = "falconsai-nsfw-uint8.onnx"
$modelFile = Join-Path $OutputDir $modelFileName
$manifestFile = Join-Path $OutputDir "model-manifest.json"
$configFile = Join-Path $baseDir "config.json"

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

Write-Host "Downloading Falconsai/nsfw_image_detection ONNX UINT8/QUInt8 (~83.3 MB, Apache-2.0) to $modelFile..."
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
    modelPath          = $manifestModelPath
    expectedSha256     = $hash
    inputWidth         = 224
    inputHeight        = 224
    labels             = @("normal", "nsfw")
    license            = "Apache-2.0"
    provenance         = "Falconsai/nsfw_image_detection exported via onnx-community/nsfw_image_detection-ONNX (onnx/model_uint8.onnx)"
    isApproved         = $isApproved
    normalization      = "MinusOneToOne"
    layout             = "Nchw"
    applySoftmax       = $true
    positiveLabelIndex = 1
    downloadUrl        = $modelUrl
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
