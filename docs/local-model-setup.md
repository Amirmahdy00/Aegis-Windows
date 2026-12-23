# Local ONNX Model Setup

Aegis-Windows intentionally ships **no** model weights and never downloads models automatically. Until an approved, permissively licensed local ONNX model is configured and verified, `FailClosedUnverifiedClassifier` remains active and no enforcement action is triggered.

## Verification Requirements (`ModelManifestVerifier`)
Before any local model can be marked verified, its `ModelManifest` must satisfy **all** of the following checks:
1. `IsApproved == true`
2. Non-empty `License` (permissive & reviewed) and `Provenance`
3. Valid input dimensions (`InputWidth > 0`, `InputHeight > 0`) and non-empty `Labels`
4. `ModelPath` exists on the local disk
5. Computed **SHA-256** digest matches `ExpectedSha256` exactly

Any failure returns `IsVerified = false` and keeps the system in **DegradedFailClosed** mode.

## Steps to Plug In an Approved Model Later
1. Choose a permissively licensed, locally vetted ONNX classification model and document it in `docs/model-card.md` and `third_party/NOTICES.md`.
2. Compute its SHA-256 digest on Windows:
   ```powershell
   Get-FileHash .\path\to\model.onnx -Algorithm SHA256
   ```
3. Store the `.onnx` file outside the public repo in a local read-only directory.
4. Populate `ModelManifest` with the exact path, hash, dimensions, labels, license, and provenance, then verify with `ModelManifestVerifier.Verify(manifest)`.
5. Calibrate threshold/confirmation placeholders in the **Settings** tab using synthetic test fixtures before enabling live enforcement.
