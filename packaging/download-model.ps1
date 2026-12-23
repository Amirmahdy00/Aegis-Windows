param(
    [string]$OutputDir = (Join-Path (Join-Path $env:LOCALAPPDATA "AegisWindows") "models"),
    [switch]$Approve,
    [switch]$UseRelativeModelPath,
    [switch]$UpdateConfig
)

$ErrorActionPreference = "Stop"

$modelUrl = "https://huggingface.co/onnx-community/nsfw_image_detection-ONNX/resolve/main/onnx/model_int8.onnx"
$baseDir = Join-Path $env:LOCALAPPDATA "AegisWindows"
$modelFileName = "falconsai-nsfw-int8.onnx"
$modelFile = Join-Path $OutputDir $modelFileName
$manifestFile = Join-Path $OutputDir "model-manifest.json"
$configFile = Join-Path $baseDir "config.json"

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

Write-Host "Downloading Falconsai/nsfw_image_detection ONNX INT8 (~83.3 MB, Apache-2.0) to $modelFile..."
Invoke-WebRequest -Uri $modelUrl -OutFile $modelFile -UseBasicParsing

$hash = (Get-FileHash -Path $modelFile -Algorithm SHA256).Hash
Write-Host "Computed SHA-256: $hash"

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
    provenance         = "Falconsai/nsfw_image_detection exported via onnx-community/nsfw_image_detection-ONNX (onnx/model_int8.onnx)"
    isApproved         = $isApproved
    normalization      = "MinusOneToOne"
    layout             = "Nchw"
    applySoftmax       = $true
    positiveLabelIndex = 1
    downloadUrl        = $modelUrl
}

$manifest | ConvertTo-Json -Depth 4 | Set-Content -Path $manifestFile -Encoding UTF8
Write-Host "Wrote manifest: $manifestFile (modelPath=$manifestModelPath, isApproved=$isApproved)"

if ($UpdateConfig -and (Test-Path $configFile)) {
    $cfg = Get-Content -Path $configFile -Raw | ConvertFrom-Json
    $cfg | Add-Member -NotePropertyName ModelManifestPath -NotePropertyValue $manifestFile -Force
    $cfg | ConvertTo-Json -Depth 6 | Set-Content -Path $configFile -Encoding UTF8
    Write-Host "Updated ModelManifestPath in $configFile"
}
