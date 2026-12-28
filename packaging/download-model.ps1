param(
    [string]$OutputDir = (Join-Path (Join-Path $env:LOCALAPPDATA "AegisWindowsLite") "models"),
    [switch]$Approve,
    [switch]$UseRelativeModelPath,
    [switch]$UpdateConfig
)

$ErrorActionPreference = "Stop"

# Lightweight NudeNet v3 YOLOv8n ONNX detector (12,150,158 bytes / ~11.6 MiB).
# Upstream license: AGPL-3.0 (notAI-tech/NudeNet LICENSE; note PyPI metadata lists MIT).
# Pinned to verified upstream commit 6ccc81c6c305cccfd46d92b414f8a5c0a816574d.
$modelUrl = "https://raw.githubusercontent.com/notAI-tech/NudeNet/6ccc81c6c305cccfd46d92b414f8a5c0a816574d/nudenet/320n.onnx"
$expectedBytes = 12150158
$referenceSha256 = "776773DD37D99AA2FFE63BEC9F92A835D82F3E40D627FFB47D9C3455AEC600AA"
$baseDir = Join-Path $env:LOCALAPPDATA "AegisWindowsLite"
$modelFileName = "320n.onnx"
$modelFile = Join-Path $OutputDir $modelFileName
$manifestFile = Join-Path $OutputDir "model-manifest.json"
$configFile = Join-Path $baseDir "config.json"

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

$maxAttempts = 5
$backoffSeconds = @(3, 6, 12, 20)

Write-Host "Downloading NudeNet v3 320n.onnx (YOLOv8n, ~11.6 MiB, AGPL-3.0) to $modelFile..."
for ($attempt = 1; $attempt -le $maxAttempts; $attempt++) {
    try {
        if ($attempt -gt 1) {
            Write-Host "Download attempt $attempt of $maxAttempts..."
        }
        Invoke-WebRequest -Uri $modelUrl -OutFile $modelFile -UseBasicParsing
        break
    } catch {
        if (Test-Path $modelFile) {
            Remove-Item -Path $modelFile -Force -ErrorAction SilentlyContinue
        }

        $statusCode = $null
        if ($_.Exception.Response -and $null -ne $_.Exception.Response.StatusCode) {
            $statusCode = [int]$_.Exception.Response.StatusCode
        }
        $msg = $_.Exception.Message
        $isTransient = ($statusCode -eq 429) -or
            ($null -ne $statusCode -and $statusCode -ge 500 -and $statusCode -le 599) -or
            ($msg -match 'Backend\.max_conn|503|429|timeout|timed out|connection.*reset|temporarily unavailable')

        if (-not $isTransient -or $attempt -eq $maxAttempts) {
            throw
        }

        $delay = $backoffSeconds[[Math]::Min($attempt - 1, $backoffSeconds.Count - 1)]
        $codeLabel = if ($null -ne $statusCode) { "HTTP $statusCode" } else { "transient error" }
        Write-Warning "Attempt $attempt/$maxAttempts failed (${codeLabel}: $msg). Retrying in ${delay}s..."
        Start-Sleep -Seconds $delay
    }
}

$fileInfo = Get-Item -Path $modelFile
if ($fileInfo.Length -ne $expectedBytes) {
    throw "Downloaded model size mismatch: got $($fileInfo.Length) bytes, expected $expectedBytes bytes ($modelFile)."
}

$hash = (Get-FileHash -Path $modelFile -Algorithm SHA256).Hash
Write-Host "Computed SHA-256: $hash ($($fileInfo.Length) bytes)"
if ($hash -ne $referenceSha256) {
    Write-Warning "SHA-256 ($hash) differs from reference LFS digest ($referenceSha256). Verify upstream commit before approving."
}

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

$labels = @(
    "FEMALE_GENITALIA_COVERED",
    "FACE_FEMALE",
    "BUTTOCKS_EXPOSED",
    "FEMALE_BREAST_EXPOSED",
    "FEMALE_GENITALIA_EXPOSED",
    "MALE_BREAST_EXPOSED",
    "ANUS_EXPOSED",
    "FEET_EXPOSED",
    "BELLY_COVERED",
    "FEET_COVERED",
    "ARMPITS_COVERED",
    "ARMPITS_EXPOSED",
    "FACE_MALE",
    "BELLY_EXPOSED",
    "MALE_GENITALIA_EXPOSED",
    "ANUS_COVERED",
    "FEMALE_BREAST_COVERED",
    "BUTTOCKS_COVERED"
)

$manifest = [ordered]@{
    modelPath                    = $manifestModelPath
    expectedSha256               = $hash
    inputWidth                   = 320
    inputHeight                  = 320
    labels                       = $labels
    targetLabelIndices           = @(2, 3, 4, 6, 14)
    detectionConfidenceThreshold = 0.25
    nmsIouThreshold              = 0.45
    license                      = "AGPL-3.0 (notAI-tech/NudeNet LICENSE; note PyPI metadata discrepancy listing MIT)"
    provenance                   = "notAI-tech/NudeNet v3 YOLOv8n (nudenet/320n.onnx, commit 6ccc81c6c305cccfd46d92b414f8a5c0a816574d, 12150158 bytes)"
    isApproved                   = $isApproved
    normalization                = "ZeroToOne"
    layout                       = "Nchw"
    resizeMode                   = "Letterbox"
    outputFormat                 = "YoloV8"
    applySoftmax                 = $false
    positiveLabelIndex           = 4
    downloadUrl                  = $modelUrl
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
