# Aegis-Windows

**Windows Adult-Content Enforcement: Stage A Desktop Application (Fail-Closed)**

> **Status:** Core Stage A modules, WinForms GUI (`Aegis.DesktopGui`), interactive CLI (`Aegis.Desktop`), CPU ONNX Runtime pipeline, per-HWND Win32 capture, Stage B policy-state IPC contract/dispatcher, packaging templates, and unit tests are implemented on `main`. Live visual enforcement remains **fail-closed** until a verified, permissively licensed local ONNX model is configured and Windows CI / live `PrintWindow` capture checks are completed.

## Key Modules (`src/`)
- `SharedContracts/` — Immutable records & enums
- `Policy/` — `TargetRegistry`, `ScheduleEngine`, `DecisionEngine`
- `Storage/` — `JsonLinesAuditStore` (metadata-only), `JsonConfigStore` (fail-closed validation)
- `Capture/` — `Win32WindowDiscovery` (no titles), `Win32WindowCaptureAdapter` (per-HWND `PrintWindow`, no whole-desktop fallback), `CapturedFrame` (memory-zeroing)
- `Inference/` — `BoundedDropOldestQueue<T>`, `ImagePreprocessor`, `ModelManifestVerifier`, `OnnxContentClassifier` (`Microsoft.ML.OnnxRuntime` CPU-only)
- `ProcessControl/` — `RunningProcessEnumerator`, `ProcessController` (live identity revalidation, no recursive tree kill)
- `SessionAgent/` — `SessionAgentOrchestrator`, `MonitoringHost` (`PeriodicTimer`), `StartupRegistrationHelper` (opt-in HKCU Run)
- `PolicyService/` — `PolicyServiceContract`, `PolicyControlDispatcher`, `NamedPipePolicyServer` (Stage B policy-state only, not auto-installed)
- `DesktopGui/` — WinForms host (Status & Health, Targets, Schedule, Settings, Audit & Privacy) + `TrayIconFactory` (state-colored shield icon)
- `Desktop/` — Interactive console & CLI host

## Key Docs
- `docs/implementation-plan.md`, `docs/architecture.md`, `docs/threat-model.md`, `docs/privacy.md`, `docs/scheduling.md`, `docs/test-plan.md`
- `docs/local-model-setup.md`, `docs/model-card.md`, `docs/performance.md`, `docs/ci-setup.md`
- `docs/adr/0001`–`0003`
- `third_party/NOTICES.md` — Dependency & license inventory (`Microsoft.ML.OnnxRuntime` `1.19.2` MIT in `Aegis.Inference`; zero other third-party deps in `src/`)
