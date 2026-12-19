# Aegis Windows

A standalone Windows implementation of Aegis focused on **local, offline adult-content detection and safe closing for user-selected applications**.

## Product goal

1. The user selects desktop applications from the installed-app catalog.
2. Aegis monitors only the active foreground window of those selected applications.
3. Frames are captured into transient RAM (never saved to disk) via Windows Graphics Capture.
4. A lazy-loaded local ONNX model classifies visible content offline (`Adult` / `NonAdult` / `Uncertain`).
5. A multi-frame consensus decision engine confirms sustained adult content with intensity-based thresholds and cooldown.
6. Only the confirmed selected application is closed safely (`WM_CLOSE` first, identity-verified force-close fallback only if needed).

The same protection path applies to browsers, chat apps, video players, image viewers, and games.

## Architecture

- **Aegis.UI:** WPF dashboard for selecting applications, configuring intensity/startup, and viewing Agent health, AI Engine status, and privacy-safe action logs.
- **Aegis.Core:** Shared settings, status store, action log store, AI contracts, and multi-frame decision engine.
- **Aegis.ActivityAgent:** Unelevated per-user background process owning foreground tracking, DPI/multi-monitor capture, local ONNX inference, decision evaluation, and safe closing.
- **Local data:** `%LOCALAPPDATA%\Aegis\` (no Windows Service required).

Default profile: `Balanced` intensity • `Local` processing • `Selected Applications Only` • `Screenshot Storage: Disabled`.

## Development status

All seven roadmap stages are implemented in code and verified by CI builds/packaging (`win-x64` self-contained). **Runtime testing on target Windows PCs, real-model accuracy calibration, and code signing have not yet been performed.**

| Stage | Status |
| :--- | :--- |
| 1. Selected-app discovery & monitoring | Implemented (runtime validation pending) |
| 2. Foreground window capture (WGC + D3D11) | Implemented / CI-green (runtime pending) |
| 3. Local ONNX classifier (`Falconsai/nsfw_image_detection`, Apache-2.0) | Implemented / CI-green (runtime & model pending) |
| 4. Multi-frame decision engine (`Light`/`Balanced`/`Strict` + cooldown) | Implemented / CI-green (runtime pending) |
| 5. Safe identity-verified window closer & action log | Implemented / CI-green (runtime pending) |
| 6. Resource optimization (buffer reuse, battery awareness, idle unload) | Implemented / CI-green (runtime pending) |
| 7. Dashboard UI, per-user installer/uninstaller & docs | Implemented / CI-green (signing & E2E testing pending) |

See [docs/PRODUCT_ROADMAP.md](docs/PRODUCT_ROADMAP.md) and [docs/PRIVACY.md](docs/PRIVACY.md) for details.

## Local AI model setup (offline)

Aegis does not bundle or download model weights automatically. Download the Apache-2.0 ONNX export of `Falconsai/nsfw_image_detection` (recommended: `model_int8.onnx` / `model_quantized.onnx`, ~83 MB) and place it at:

```text
%LOCALAPPDATA%\Aegis\models\nsfw_image_detection.onnx
```

Or pass `-ModelPath` to `scripts/Install-Aegis.ps1`. While no model file is present, Aegis reports `NO MODEL`, returns `Uncertain` for every frame, and never closes any application.

## Requirements

- Windows 10 version 2004 (build 19041) or later (required to guarantee cursor exclusion via `IsCursorCaptureEnabled = false`).
- 64-bit Windows (`win-x64`).

## Per-user install & uninstall

From an extracted CI publish artifact folder containing `publish\`:

```powershell
# Install (optionally copying an offline ONNX model file)
.\scripts\Install-Aegis.ps1 -PublishRoot .\publish -ModelPath C:\path\to\model_int8.onnx

# Uninstall binaries and startup entry (preserves settings, logs, and model)
.\scripts\Uninstall-Aegis.ps1

# Uninstall and also remove the local model file
.\scripts\Uninstall-Aegis.ps1 -RemoveModel

# Uninstall and remove all local data under %LOCALAPPDATA%\Aegis
.\scripts\Uninstall-Aegis.ps1 -RemoveUserData
```

## Legacy installation cleanup

If an older elevated `AegisProtection` Windows Service build is still installed:

```powershell
.\scripts\Remove-LegacyAegisService.ps1
```
