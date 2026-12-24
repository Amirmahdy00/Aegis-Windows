# Local ONNX Model Setup

Aegis-Windows keeps the Git repository clean and commits **no** `.onnx` model weights. The selected model is **`Falconsai/nsfw_image_detection`** exported as **`onnx-community/nsfw_image_detection-ONNX`** (`onnx/model_uint8.onnx`, `QUInt8`, Apache-2.0, ~83.3 MB — used instead of signed `model_int8.onnx` to avoid the ONNX Runtime CPU `ConvInteger(10)` error).

## One-Command Setup (Windows)
Run from the repository root:
```powershell
.\packaging\download-model.ps1 -UpdateConfig
```
This script:
1. Downloads `onnx/model_uint8.onnx` into `%LOCALAPPDATA%\AegisWindows\models\falconsai-nsfw-uint8.onnx`.
2. Computes its exact SHA-256 digest via `Get-FileHash -Algorithm SHA256`.
3. Writes `%LOCALAPPDATA%\AegisWindows\models\model-manifest.json` (UTF-8 without BOM) with the pinned hash and prompts you before setting `isApproved: true`.
4. Updates `ModelManifestPath` in `%LOCALAPPDATA%\AegisWindows\config.json` (when `-UpdateConfig` is supplied).

The template manifest `config/model-manifest.falconsai-uint8.json` intentionally keeps `expectedSha256: "COMPUTE_AND_PIN_AFTER_DOWNLOAD"` and `isApproved: false` so fail-closed verification is never bypassed.
