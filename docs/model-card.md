# Model Card (Template — Blocked / Unverified)

> **Status:** **BLOCKED — No verified, permissively licensed local ONNX model selected yet.**  
> Until every required field below is completed and verified, `FailClosedUnverifiedClassifier` remains active and returns `ClassifierStatus.ModelUnavailable`.

## Provenance & Integrity
- **Model Name / Version:** `TBD (none approved)`
- **Upstream Source / Repository:** `TBD`
- **License:** `TBD (must be permissive & verified before shipping or downloading)`
- **SHA-256 Digest:** `TBD`
- **Format:** Local ONNX only (no remote inference endpoints)

## Input / Output Specification
- **Input Format:** Transient volatile RAM image tensor only (no disk paths, no persisted frames)
- **Expected Dimensions / Normalization:** `TBD`
- **Output Labels:** Numeric confidence score `[0.0, 1.0]` mapped to policy thresholds in `DecisionEngine`
- **Prohibited Outputs:** No stored embeddings, thumbnails, OCR dumps, or raw pixel artifacts

## Limitations & Failure Modes
- Must fail closed on missing model, checksum mismatch, corrupt tensor, or runtime error.
- Single-frame false positives must be mitigated by distinct-frame confirmation + grace period (not model confidence alone).
- Protected/occluded/minimized surfaces cannot be inspected and report `NotInspectable*`.

## Verification Gate
- [ ] License reviewed and recorded in `third_party/NOTICES.md`
- [ ] SHA-256 digest pinned and verified prior to load
- [ ] Offline execution verified (V1)
- [ ] Zero frame persistence verified (V4)
- [ ] Synthetic false-positive / false-negative baseline recorded (V2)
