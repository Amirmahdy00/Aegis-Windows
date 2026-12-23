# Threat Model

> **Status:** Aligned with Stage A implementation (`main`). No admin-proof claims.

## 1. Implemented Mitigations
- **Exact process-instance binding (`TargetRegistry`, `ProcessController`):** Binds PID + `CreationTimeUtc` + `NormalizedPath` + optional `SignerThumbprint`. Rejects same-name lookalikes, PID reuse, and signer mismatch; never performs recursive process-tree kill.
- **No covert operation (`Aegis.DesktopGui`, `TrayIconFactory`, `StartupRegistrationHelper`):** Visible state-colored shield tray icon with Open/Exit menu items; opt-in HKCU Run startup entry (`"AegisWindows"`) disabled by default; zero stealth hooks or kernel drivers.
- **Per-HWND capture only (`Win32WindowDiscovery`, `Win32WindowCaptureAdapter`):** Enumerates handles/PIDs only (no titles). Uses `PrintWindow` strictly on verified target `HWND`s with zero `GetDesktopWindow()` or whole-desktop `BitBlt` fallback.
- **Model integrity (`ModelManifestVerifier`, `OnnxContentClassifier`):** Fails closed unless `IsApproved == true`, license/provenance are present, file exists, and computed SHA-256 matches pinned digest.
- **Stage B control-plane isolation (`NamedPipePolicyServer`):** Policy-state read/write and health status only; rejects non-admin writes and disallowed commands (no privileged process-kill interface; not auto-installed).

## 2. Realistic Administrator Limits
User-mode software on Windows cannot defeat a determined local Administrator, Safe Mode boot, offline disk edit, or kernel debugger.
