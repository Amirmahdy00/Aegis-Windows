# ADR-0002: Zero Frame Persistence and Fail-Closed Defaults

- **Status:** Accepted
- **Date:** 2026-12-23

## Context
Processing visual content carries high privacy risk if frames leak to disk, crash dumps, logs, or external services. Likewise, enforcing actions on stale, missing, or uncertain evidence causes harmful false positives.

## Decision
1. Keep all captured frames strictly in volatile RAM and zero/dispose buffers immediately (`CapturedFrame.Dispose()`).
2. Store only allowlisted metadata in `JsonLinesAuditStore` (no frames, titles, URLs, thumbnails, or embeddings).
3. Never fall back to whole-desktop capture.
4. Fail closed (no enforcement action) when schedule is inactive, frame is stale, surface is `NotInspectable`, identity is uncertain, or model weights are missing/unverified (`FailClosedUnverifiedClassifier`).

## Consequences
- Strong privacy guarantee and safe behavior during degraded states.
- Requires selecting and verifying a local ONNX model before active enforcement can run.
