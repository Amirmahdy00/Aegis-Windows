# Aegis-Windows Lite

**Standalone Lightweight Variant (NudeNet v3 `320n.onnx` / YOLOv8n, ~11.6 MiB)**

> **Branch:** `lite` (branched from `main` commit `c0106cc56e30050655e577eb72924da18bc4087b`). The heavy `Falconsai` build on `main` is untouched.
> **Side-by-side isolation:** Config and audit logs live in `%LOCALAPPDATA%\AegisWindowsLite\` so Lite never collides with `%LOCALAPPDATA%\AegisWindows\`.

## Model Contract
- **Model:** NudeNet v3 YOLOv8n (`320n.onnx`, `12,150,158` bytes / ~11.6 MiB)
- **Source:** `notAI-tech/NudeNet` (`nudenet/320n.onnx`), pinned to commit `6ccc81c6c305cccfd46d92b414f8a5c0a816574d`
- **License:** **AGPL-3.0** (upstream `LICENSE` / `LICENSE.md`; note PyPI metadata discrepancy listing MIT)
- **Input:** `NCHW`, `float32`, `[1, 3, 320, 320]`, RGB scaled `0.0..1.0` (`ZeroToOne`), `Letterbox` aspect-ratio-preserving resize with gray `(114, 114, 114)` padding
- **Output:** `[1, 22, 2100]` (`cx, cy, w, h` + 18 class scores; transposed `[1, 2100, 22]` handled defensively), class-aware NMS (`iou=0.45`, `conf=0.25`)
- **Default Target Classes (`targetLabelIndices`):** `[2, 3, 4, 6, 14]` (`BUTTOCKS_EXPOSED`, `FEMALE_BREAST_EXPOSED`, `FEMALE_GENITALIA_EXPOSED`, `ANUS_EXPOSED`, `MALE_GENITALIA_EXPOSED`)

## Tamper / Stop / Uninstall Resistance
Branch `lite` includes layered, non-malware Windows friction controls:
- **Time-lock & cooldown:** `src/Policy/TamperGuard.cs` locks Pause, Exit, target removal, schedule loosening, and uninstall during active windows, with persisted cooldown change requests.
- **Transparent watchdog:** `src/SessionAgent/AgentWatchdog.cs` monitors heartbeat freshness and restarts during active windows with bounded restart caps and exponential backoff.
- **Uninstall guard & hardened Admin setup:** `packaging/Uninstall-Guard.ps1` (wired into `packaging/AegisWindows.iss`) and `packaging/Install-AegisService.ps1` (optional standard Windows Service recovery + NTFS ACLs).
- **Best setup:** Install with a dedicated **Administrator** account and use a **Standard User** account daily. Local Administrators, Safe Mode, and physical access can always bypass user-mode software. See [`docs/tamper-resistance.md`](docs/tamper-resistance.md).

## Local Build & Model Download
```powershell
pwsh packaging\publish-win-x64.ps1
```
This builds `Aegis.DesktopGui` into `artifacts\win-x64-lite`, downloads `320n.onnx` (~11.6 MiB), verifies its exact byte size, computes SHA-256, and writes a BOM-free UTF-8 `models\model-manifest.json` with a relative path.

## Key Docs
- `docs/tamper-resistance.md` — Layered tamper/stop/uninstall resistance, Standard User setup, boundaries, and Admin recovery
- `docs/local-model-setup.md` — Model setup, exact 18-class table, and license notes
- `third_party/NOTICES.md` — Dependency & license inventory
