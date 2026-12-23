# Test Plan & V1–V9 Acceptance Matrix

> **Status:** Automated unit tests implemented under `tests/Unit/`; live Windows/CI execution and verified ONNX model checks remain pending.

## Unit Test Coverage (`tests/Unit/`)
- **V1 / V3 Identity:** `TargetRegistryTests.cs`, `FailClosedTests.cs` (`ProcessController`)
- **V2 Scheduling & DST:** `ScheduleEngineTests.cs` (`[Start, End)`, overlaps, overnight wrap, DST spring-forward shift, DST fall-back earlier instant, clock jumps)
- **Decision Engine:** `DecisionEngineTests.cs` (single positive rejected, stale frame rejected, instance change reset, inactive schedule block, grace period)
- **V5 Bounded Queue & Monitoring:** `BoundedInferenceQueueTests.cs`, `MonitoringHostTests.cs`
- **V6 Privacy & Config:** `AuditStoreTests.cs`, `JsonConfigStoreTests.cs`, `ImagePreprocessorTests.cs`
- **V8 Fail-Closed & Model Integrity:** `ModelManifestVerifierTests.cs`, `OnnxContentClassifierTests.cs`, `FailClosedTests.cs`, `NamedPipePolicyServerTests.cs`, `StartupRegistrationHelperTests.cs`, `DesktopCliTests.cs`

## Remaining External Verification
- Run full `dotnet restore / build / test` on `windows-latest` CI.
- Validate live `Win32WindowDiscovery` and `Win32WindowCaptureAdapter` (`PrintWindow`) on Windows 10/11 (including hardware-accelerated and protected windows).
- Verify an approved, permissively licensed local ONNX model with pinned SHA-256 and calibrated thresholds.
