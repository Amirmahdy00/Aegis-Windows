# Local ONNX Model Setup (Lite — NudeNet v3 `320n.onnx`)

Aegis-Windows Lite keeps the Git repository clean and commits **no** `.onnx` model weights. On branch **`lite`**, the selected model is **NudeNet v3 `320n.onnx` (YOLOv8n)** from **`notAI-tech/NudeNet`** (`12,150,158` bytes / ~11.6 MiB, pinned to upstream commit `6ccc81c6c305cccfd46d92b414f8a5c0a816574d`).

> **License Note:** The upstream `notAI-tech/NudeNet` repository `LICENSE` and `LICENSE.md` files specify **AGPL-3.0**. Note that older/third-party PyPI metadata has inconsistently listed MIT — treat `320n.onnx` as **AGPL-3.0** and review obligations before redistributing.

## One-Command Setup (Windows)
Run from the repository root:
```powershell
.\packaging\download-model.ps1 -UpdateConfig
```
This script:
1. Downloads `nudenet/320n.onnx` into `%LOCALAPPDATA%\AegisWindowsLite\models\320n.onnx`.
2. Verifies the exact file size (`12,150,158` bytes).
3. Computes its exact SHA-256 digest via `Get-FileHash -Algorithm SHA256` (reference LFS digest: `776773DD37D99AA2FFE63BEC9F92A835D82F3E40D627FFB47D9C3455AEC600AA`).
4. Writes `%LOCALAPPDATA%\AegisWindowsLite\models\model-manifest.json` (UTF-8 without BOM) with the pinned hash and prompts you before setting `isApproved: true`.
5. Updates `ModelManifestPath` in `%LOCALAPPDATA%\AegisWindowsLite\config.json` (when `-UpdateConfig` is supplied).

The template manifest `config/model-manifest.nudenet-320n-lite.json` intentionally keeps `expectedSha256: "COMPUTE_AND_PIN_AFTER_DOWNLOAD"` and `isApproved: false` so fail-closed verification is never bypassed.

## Input / Output Contract
- **Input Tensor:** `NCHW`, `float32`, `[1, 3, 320, 320]`, RGB scaled `0.0..1.0` (`ZeroToOne`)
- **Resize Mode:** `Letterbox` (aspect-ratio-preserving bilinear resize centered with gray `(114, 114, 114)` padding)
- **Output Tensor:** `[1, 22, 2100]` (4 box attributes `cx, cy, w, h` + 18 class scores; transposed `[1, 2100, 22]` also handled defensively)
- **Post-Processing:** Class-aware NMS (`nmsIouThreshold: 0.45`, `detectionConfidenceThreshold: 0.25`); returns the highest surviving confidence among configured `targetLabelIndices`.

## Exact 18-Class Label Order (`nudenet/nudenet.py` `__labels`)
| Index | Label | Enabled by Default |
| --- | --- | --- |
| 0 | `FEMALE_GENITALIA_COVERED` | No |
| 1 | `FACE_FEMALE` | No |
| 2 | `BUTTOCKS_EXPOSED` | **Yes** |
| 3 | `FEMALE_BREAST_EXPOSED` | **Yes** |
| 4 | `FEMALE_GENITALIA_EXPOSED` | **Yes** |
| 5 | `MALE_BREAST_EXPOSED` | No |
| 6 | `ANUS_EXPOSED` | **Yes** |
| 7 | `FEET_EXPOSED` | No |
| 8 | `BELLY_COVERED` | No |
| 9 | `FEET_COVERED` | No |
| 10 | `ARMPITS_COVERED` | No |
| 11 | `ARMPITS_EXPOSED` | No |
| 12 | `FACE_MALE` | No |
| 13 | `BELLY_EXPOSED` | No |
| 14 | `MALE_GENITALIA_EXPOSED` | **Yes** |
| 15 | `ANUS_COVERED` | No |
| 16 | `FEMALE_BREAST_COVERED` | No |
| 17 | `BUTTOCKS_COVERED` | No |

`FACE_*`, `FEET_*`, `ARMPITS_*`, `BELLY_EXPOSED`, `MALE_BREAST_EXPOSED`, and all `*_COVERED` classes are excluded by default so false positives stay low. Adjust `targetLabelIndices` in `model-manifest.json` to customize.
