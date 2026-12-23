# Architecture Overview

> **Status:** Stage A desktop codebase implemented (`net8.0` / `net8.0-windows`); live visual enforcement remains **fail-closed** until a verified local ONNX model is configured and Windows capture is validated on an interactive desktop.

## 1. Module Inventory

| Project | Key Types | Responsibility |
| --- | --- | --- |
| `SharedContracts` | `ProcessInstanceId`, `TargetPolicy`, `ScheduleWindow`, `FrameMetadata`, `InferenceScore`, `EnforcementDecision`, `AuditEvent`, `HealthState` | Immutable contracts shared across all modules |
| `Policy` | `TargetRegistry`, `ScheduleEngine`, `DecisionEngine` | Strong identity validation, local wall-clock `[Start, End)` + DST scheduling, multi-frame confirmation + grace period |
| `Storage` | `JsonLinesAuditStore`, `JsonConfigStore` | Metadata-only audit store with retention pruning; fail-closed JSON config store |
| `Capture` | `IWindowCaptureAdapter`, `CapturedFrame`, `Win32WindowDiscovery`, `Win32WindowCaptureAdapter`, `WindowsGraphicsCaptureAdapterStub` | Read-only handle/PID window discovery (no titles) and per-HWND `PrintWindow` capture into volatile RAM (no whole-desktop fallback) |
| `Inference` | `BoundedDropOldestQueue<T>`, `ImagePreprocessor`, `ModelManifestVerifier`, `OnnxContentClassifier`, `FailClosedUnverifiedClassifier` | Bounded drop-oldest queue, in-memory tensor preprocessing, SHA-256 manifest gate, CPU-only ONNX Runtime inference |
| `ProcessControl` | `RunningProcessEnumerator`, `ProcessController` | Accessible process metadata enumeration; live identity revalidation before graceful close or opt-in single-process termination |
| `SessionAgent` | `SessionAgentOrchestrator`, `MonitoringHost`, `StartupRegistrationHelper` | Orchestration loop, cancellable `PeriodicTimer` host, opt-in transparent HKCU Run startup helper |
| `PolicyService` | `PolicyServiceContract`, `PolicyControlDispatcher`, `NamedPipePolicyServer` | Optional Stage B least-privilege policy-state IPC boundary (no process-kill interface, not auto-installed) |
| `DesktopGui` | `MainForm`, `TrayIconFactory` | WinForms GUI (Status, Targets, Schedule, Settings, Audit & Privacy) with leak-free state-colored shield tray icon |
| `Desktop` | `CliRunner`, `Program` | Cross-platform interactive console / CLI host |

## 2. Trust Boundaries
1. **TB-1 (Stage A ↔ Stage B):** `PolicyControlDispatcher` enforces read/write ACLs (non-admin writes rejected; unknown commands rejected).
2. **TB-2 (RAM ↔ Disk):** `CapturedFrame` and `ImagePreprocessor` tensors live strictly in volatile RAM and are cleared/disposed immediately. Only allowlisted metadata reaches `JsonLinesAuditStore`.
3. **TB-3 (Local ↔ Network):** Zero outbound inference or telemetry traffic.
4. **TB-4 (Software ↔ Local Admin):** Local Windows Administrators remain outside the tamper boundary.
