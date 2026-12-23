param(
    [switch]$Approve,
    [switch]$UpdateConfig
)

$ErrorActionPreference = "Stop"

$modelUrl = "https://huggingface.co/onnx-community/nsfw_image_detection-ONNX/resolve/main/onnx/model_int8.onnx"
$baseDir = Join-Path $env:LOCALAPPDATA "AegisWindows"
$modelsDir = Join-Path $baseDir "models"
$modelFile = Join-Path $modelsDir "falconsai-nsfw-int8.onnx"
$manifestFile = Join-Path $modelsDir "model-manifest.json"
$configFile = Join-Path $baseDir "config.json"

New-Item -ItemType Directory -Force -Path $modelsDir | Out-Null

Write-Host "Downloading Falconsai/nsfw_image_detection ONNX INT8 (~83.3 MB, Apache-2.0)..."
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

$manifest = [ordered]@{
    modelPath          = $modelFile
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
Write-Host "Wrote manifest: $manifestFile (isApproved=$isApproved)"

if ($UpdateConfig -and (Test-Path $configFile)) {
    $cfg = Get-Content -Path $configFile -Raw | ConvertFrom-Json
    $cfg | Add-Member -NotePropertyName ModelManifestPath -NotePropertyValue $manifestFile -Force
    $cfg | ConvertTo-Json -Depth 6 | Set-Content -Path $configFile -Encoding UTF8
    Write-Host "Updated ModelManifestPath in $configFile"
}
