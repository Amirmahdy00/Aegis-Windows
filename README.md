# Aegis-Windows Lite

**Standalone Lightweight Variant (Yahoo Open-NSFW ONNX, ~22.7 MiB)**

> **Branch:** `lite` (branched from `main` commit `c0106cc56e30050655e577eb72924da18bc4087b`). The heavy `Falconsai` build on `main` is untouched.
> **Side-by-side isolation:** Config and audit logs live in `%LOCALAPPDATA%\AegisWindowsLite\` so Lite never collides with `%LOCALAPPDATA%\AegisWindows\`.

## Model Contract
- **Model:** Yahoo Open-NSFW (`open_nsfw.onnx`, 23,792,792 bytes / ~22.7 MiB)
- **Source:** `Robinbinu/yahoo-open-nsfw-onnx` (weights from `bhky/opennsfw2` / `yahoo/open_nsfw`), pinned to commit `835f53e93d178e4f4434700073306602d318ffac`
- **License:** Weights **BSD 2-Clause** (Yahoo Inc., 2016); packaging repo **MIT**
- **Input:** dynamic name, `float32`, **NHWC** `(N, 224, 224, 3)`
- **Preprocessing:** bilinear resize `256×256` -> center crop `224×224` -> **BGR** -> subtract `[104, 117, 123]` (no `1/255` scaling; pure in-memory without JPEG round-trip)
- **Output:** `(N, 2)` `[P(SFW), P(NSFW)]`, softmax inside graph (`applySoftmax: false`, `positiveLabelIndex: 1`)

## Local Build & Model Download
```powershell
pwsh packaging\publish-win-x64.ps1
```
This builds `Aegis.DesktopGui` into `artifacts\win-x64-lite`, downloads `open_nsfw.onnx` (~22.7 MiB), verifies its size, computes SHA-256, and writes a BOM-free UTF-8 `models\model-manifest.json`.

## CI Note (Manual Tweak)
`.github/workflows/build.yml` was intentionally not modified on `lite`. To have GitHub Actions build `lite` automatically, add `lite` to the `branches:` trigger list under `on.push` in `.github/workflows/build.yml`.
