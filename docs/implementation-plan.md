# Implementation Plan (M0–M8)

> **Status:** Foundation Skeleton Implemented (Autonomous Override)  
> **Scope Locks:** Still enforced — no unverified model weights, no whole-desktop fallback, no frame persistence, no cloud processing, no PID-only actions, no recursive tree kill, no kernel drivers, and no admin-proof claims.

---

## 1. Current Repository Structure

The modular .NET 8 solution (`AegisWindows.sln`) has been scaffolded on `main`:

- `Directory.Build.props` — Shared `net8.0`, nullable, implicit usings, deterministic build settings.
- `config/defaults.json` — Conservative placeholder defaults (explicitly marked `isPlaceholder: true`).
- `src/SharedContracts/` — Immutable records/enums (`ProcessInstanceId`, `TargetPolicy`, `ScheduleWindow`, `FrameMetadata`, `InferenceScore`, `EnforcementDecision`, `AuditEvent`, `HealthState`).
- `src/Policy/` — `TargetRegistry`, `ScheduleEngine` (local wall-clock `[start, end)`, overlap merge, overnight wrap, DST gap/fold rules, clock-jump detection), and `DecisionEngine`.
- `src/Storage/` — Zero-dependency metadata-only `JsonLinesAuditStore` with age/max-entry retention pruning.
- `src/Capture/` — `IWindowCaptureAdapter`, memory-zeroing `CapturedFrame`, and `WindowsGraphicsCaptureAdapterStub` (strictly no whole-desktop fallback).
- `src/Inference/` — `BoundedDropOldestQueue<T>`, `IContentClassifier`, and `FailClosedUnverifiedClassifier`.
- `src/ProcessControl/` — `IProcessController` / `ProcessController` enforcing live identity revalidation before graceful close or optional single-process termination (never recursive tree kill).
- `src/SessionAgent/` — `SessionAgentOrchestrator` integrating all modules and stopping capture promptly outside active windows.
- `src/Desktop/` — Minimal cross-platform buildable desktop/tray scaffold entrypoint.
- `tests/Unit/` — xUnit test suite covering V1/V3 identity, V2 scheduling/DST, decision engine, V5 bounded queue, V6 privacy/audit, and V8 fail-closed behavior.

## 2. Assumptions & Dependency Notes

- **Target framework:** `net8.0` (LTS) selected for standard `windows-latest` GitHub Actions compatibility.
- **Production dependencies:** Zero third-party NuGet dependencies across all `src/` projects (`JsonLinesAuditStore` uses `System.Text.Json` from the .NET BCL).
- **Test dependencies (MIT / Apache-2.0):** `Microsoft.NET.Test.Sdk` (`17.11.1`), `xunit` (`2.9.2`), `xunit.runner.visualstudio` (`2.8.2`).

## 3. Open Blockers & Unverified Items

1. **GitHub Actions CI workflow (`.github/workflows/ci.yml`):** Automated push via the connected GitHub MCP Server returned `403 Forbidden` (`TOOL_AGENT_CONSENT_MISSING`) because workflow files require the `workflow` OAuth scope. Add `.github/workflows/ci.yml` manually or grant the `workflow` scope.
2. **Interactive Windows build & WGC validation:** The Linux authoring sandbox has no `dotnet` SDK and no interactive Windows 10/11 desktop. `dotnet restore/build/test` and live Windows Graphics Capture (`GraphicsCaptureItem`) interop remain unverified until run on Windows.
3. **Approved local ONNX model weights:** No verified, permissively licensed local ONNX model has been selected yet; `FailClosedUnverifiedClassifier` intentionally fails closed until approved weights are configured.
4. **Source blueprint reconciliation (`525fa70e.txt`):** The original attachment `525fa70e.txt` was not accessible in the authoring workspace; review and merge any remaining verbatim acceptance notes into this file when available.

## 4. Milestone Breakdown (M0–M8)

| Phase | Name | Status |
| --- | --- | --- |
| **M0** | Discovery, Scope Locks & Approvals | In progress (technical foundation scaffolded; model/WGC decisions open) |
| **M1** | Solution Skeleton & Contracts | Scaffolded in `src/SharedContracts/` & `AegisWindows.sln` |
| **M2** | Scheduling & Policy Engine | Core logic & unit tests implemented in `src/Policy/` |
| **M3** | Local Inference Pipeline | Bounded queue & fail-closed wrapper implemented; verified ONNX model pending |
| **M4** | Stage A Enforcement & UX | Desktop scaffold added; live Windows tray UI pending |
| **M5** | Stage B Service & Hardening | Planned (no system service installed in this phase) |
| **M6** | Privacy & Metadata Audit | Zero-dependency JSONL metadata-only store & privacy tests implemented |
| **M7** | Installer, Upgrade & Recovery | Planned (see `docs/installation-recovery.md`) |
| **M8** | Acceptance Verification (V1–V9) | Unit test foundation ready; live Windows V1–V9 run pending |
