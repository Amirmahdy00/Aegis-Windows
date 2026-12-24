# Model Card — Falconsai NSFW Image Detection (ONNX UINT8 / QUInt8)

> **Status:** Selected for local download via `packaging/download-model.ps1` (weights are **not** committed to Git; `config/model-manifest.falconsai-uint8.json` remains `isApproved: false` with a placeholder hash until pinned locally).

## Provenance & License
- **Base Model:** `Falconsai/nsfw_image_detection` (ViT-base, `224×224`)
- **ONNX Export:** `onnx-community/nsfw_image_detection-ONNX`, file `onnx/model_uint8.onnx` (`QUInt8`, ~83.3 MB — chosen over signed `INT8` to avoid the ONNX Runtime CPU `ConvInteger(10)` `NotImplemented` error)
- **Download URL:** `https://huggingface.co/onnx-community/nsfw_image_detection-ONNX/resolve/main/onnx/model_uint8.onnx`
- **License:** **Apache-2.0**
- **SHA-256 Digest:** Computed and pinned locally during download (`Get-FileHash -Algorithm SHA256`).

## Preprocessing & Output Contract
- **Input Tensor:** `NCHW` `float32` `[1, 3, 224, 224]`
- **Color Order:** RGB (converted from BGRA/RGBA strictly in memory)
- **Normalization:** `MinusOneToOne` — divide by `255.0`, then `(x - 0.5) / 0.5` (mean `0.5`, std `0.5`, range `[-1.0, 1.0]`)
- **Output Tensor:** Raw `logits` `[1, 2]` → numerically stable **Softmax**
- **Labels:** `{ 0: "normal", 1: "nsfw" }` (`positiveLabelIndex: 1`)

## Limitations & Safety Mitigations
- UINT8/QUInt8 quantization can introduce small score variance relative to FP32; single-frame false positives (e.g., art, medical/swimwear, warm lighting) remain possible.
- Mitigated via multi-frame confirmation (`ConfirmationCountPlaceholder`), `MaxFrameAge`, and `GracePeriod` in `DecisionEngine`.
- Missing file, unapproved manifest, or SHA-256 mismatch strictly **fails closed** (`ClassifierStatus.ModelUnavailable`).
