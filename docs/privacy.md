# Privacy Design

> **Status:** Aligned with Stage A implementation (`main`).

## Guarantees Enforced in Code
1. **Local-only inference:** `OnnxContentClassifier` uses CPU-only `Microsoft.ML.OnnxRuntime` with zero remote inference endpoints.
2. **Zero frame persistence:** `CapturedFrame.Dispose()` zeroes raw pixel buffers (`Array.Clear`); `ImagePreprocessor.ClearTensor()` zeroes float tensors in `finally`.
3. **No window titles collected:** `Win32WindowDiscovery` captures `Handle`, `ProcessId`, `IsVisible`, and `IsMinimized` only.
4. **Metadata-only audit (`JsonLinesAuditStore`):** Allowlisted fields (`EventId`, `TimestampUtc`, `EventType`, `ReasonCode`, `PolicyId`, `ProcessId`, `ConfidenceBucket`, `OpaqueErrorCode`) enforced by reflection unit test in `AuditStoreTests.cs`.
5. **Bounded retention:** Age and max-entry pruning enforced on append and manual prune.
