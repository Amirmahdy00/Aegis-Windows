# Aegis-Windows

**Windows Adult-Content Enforcement: Stage A Desktop Application**

> **Status:** Stage A desktop app (`Aegis.DesktopGui`), interactive CLI (`Aegis.Desktop`), CPU ONNX Runtime pipeline (`Falconsai/nsfw_image_detection` UINT8/QUInt8, Apache-2.0), per-HWND Win32 capture, Stage B policy-state IPC scaffold, packaging scripts, and unit tests are implemented on `main`. No `.onnx` model weights are committed to Git; `packaging/publish-win-x64.ps1` bundles the model and pinned SHA-256 `models/model-manifest.json` into the single **`app-windows-x64`** artifact at CI build time.

## Portable Package Layout (`app-windows-x64`)
- `Aegis.DesktopGui.exe` — WinForms desktop GUI (auto-discovers `models\model-manifest.json` when no override is configured, while strictly enforcing SHA-256 + `isApproved` verification)
- `models\falconsai-nsfw-uint8.onnx` — Apache-2.0 UINT8/QUInt8 ONNX model downloaded at build time (never committed to Git; avoids ONNX Runtime CPU `ConvInteger(10)` error)
- `models\model-manifest.json` — Relative-path manifest with pinned SHA-256 digest
- `config\defaults.json` & `docs\` — Conservative placeholder defaults and documentation

## Key Docs
- `docs/ci-setup.md` — Exact `.github/workflows/build.yml` snippet that builds, tests, bundles the model, and uploads `app-windows-x64`
- `docs/model-card.md`, `docs/local-model-setup.md`, `third_party/NOTICES.md`
- `docs/architecture.md`, `docs/threat-model.md`, `docs/privacy.md`, `docs/scheduling.md`, `docs/test-plan.md`
