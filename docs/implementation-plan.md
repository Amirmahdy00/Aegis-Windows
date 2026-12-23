# Implementation Plan (M0–M8)

> **Status:** Planning-Only Blueprint  
> **Rule:** Do not commit application source code, binaries, model weights, unapproved dependencies, or CI/secret credentials while in the planning-only stage.  
> *Note: Merge or reconcile any additional verbatim specifications from `525fa70e.txt` during M0 review, as that attachment was not directly readable in the workspace during initial repository creation.*

---

## 1. Objectives & Core Principles

1. **Local-first privacy:** Perform all content detection on-device with zero frame persistence and metadata-only audit logs.
2. **Deterministic scheduling:** Evaluate active enforcement windows in local wall-clock time using start-inclusive, end-exclusive `[start, end)` semantics and explicit DST rules.
3. **Honest tamper resistance:** Clearly distinguish Stage A (standard-user friction and reliability) from Stage B (elevated service hardening), without claiming defeat of a local Windows Administrator.
4. **Recoverable lifecycle:** Support clean installation, atomic upgrade, deterministic rollback, and documented admin recovery.
5. **Binary verification:** Gate release readiness on V1–V9 pass/fail acceptance checks.

## 2. Scope Locks

- Target platform: Windows desktop (exact supported builds finalized in M0).
- No cloud inference or remote screenshot upload.
- No persistence of captured images, thumbnails, or raw frame buffers.
- No silent spyware or hidden telemetry.
- Repository isolation: `Amirmahdy00/Aegis-Windows` remains independent from `Amirmahdy00/Aegis`.

## 3. Milestone Breakdown (M0–M8)

### M0 — Discovery, Scope Locks & Approvals
**Goal:** Finalize open design decisions before any implementation begins.
- Confirm supported Windows versions, runtime stack, and packaging format.
- Approve local inference runtime and model licensing strategy.
- Lock Stage A vs. Stage B threat boundary and realistic admin limits.
- Sign off on privacy guarantees, audit schema, and admin recovery mechanism.
- Reconcile any verbatim requirements from `525fa70e.txt`.
- **Exit gate:** All M0 open decisions approved in GitHub issues.

### M1 — Solution Skeleton & Contracts
**Goal:** Establish repository structure and typed contracts after M0 approval.
- Define module boundaries and IPC message schemas.
- Define configuration schema with versioned migrations.
- Define structured error codes and health-check contracts.
- **Exit gate:** Clean build skeleton and contract validation pass (no unapproved deps).

### M2 — Scheduling & Policy Engine
**Goal:** Implement deterministic schedule evaluation.
- Implement local wall-clock `[start, end)` window evaluation.
- Handle midnight wrap-around schedules.
- Implement DST spring-forward (non-existent local time) and fall-back (ambiguous local time) rules.
- Evaluate policy profiles, exceptions, and cooldown timers.
- **Exit gate:** Unit/boundary test matrix passes for V3 (scheduling & DST).

### M3 — Local Inference Pipeline
**Goal:** Deliver memory-only, on-device scoring.
- Capture/ingest frames strictly into volatile memory buffers.
- Execute approved local model with bounded CPU/GPU/memory budgets.
- Immediately release/clear frame buffers after scoring.
- Apply threshold hysteresis and consecutive-hit debouncing.
- **Exit gate:** Verified zero frame persistence and resource ceiling compliance (V1, V2, V4).

### M4 — Stage A Enforcement & UX
**Goal:** Deliver reliable standard-user enforcement and clear user-facing status.
- Connect policy decisions to approved Stage A enforcement actions.
- Provide status indicator, schedule summary, and safe notification messages.
- Handle pause/cooldown states and graceful degradation on inference errors.
- **Exit gate:** Standard-user enforcement and UX checks pass (V5).

### M5 — Stage B Service & Hardening
**Goal:** Add elevated service resilience against non-admin tampering.
- Move privileged enforcement/watchdog duties into a least-privilege Windows service.
- Harden service ACLs, configuration file ACLs, and authenticated IPC channels.
- Emit metadata-only tamper/restart events.
- **Exit gate:** Stage B resistance checks pass while documenting admin limits (V6).

### M6 — Privacy & Metadata Audit
**Goal:** Guarantee minimal, auditable logging with zero media leakage.
- Implement metadata-only audit log store (no frames, no raw media payloads).
- Enforce log rotation, retention expiry, and redaction filters.
- Provide local diagnostic export stripped of sensitive user data.
- **Exit gate:** Audit & forensic disk inspection confirms zero frame leakage (V4, V7).

### M7 — Installer, Upgrade & Recovery
**Goal:** Support safe lifecycle management on real Windows machines.
- Implement repeatable installation and clean uninstallation.
- Implement versioned config migration, atomic upgrade, and rollback on failure.
- Document and test offline/admin recovery workflow.
- **Exit gate:** Clean install, upgrade, rollback, and recovery pass (V8).

### M8 — Acceptance Verification (V1–V9) & Release Gate
**Goal:** Run the full binary verification matrix before any release tag.
- Execute V1–V9 acceptance tests on clean target Windows environments.
- Record pass/fail evidence and known residual limitations.
- Complete final security, privacy, and documentation audit.
- **Exit gate:** All required V1–V9 checks pass (V9).

## 4. Open Decisions Register

| ID | Topic | Options / Considerations | Owner | Status |
| --- | --- | --- | --- | --- |
| D-01 | Target Windows versions | Win 10 22H2+ / Win 11 23H2+ | Maintainer | Open |
| D-02 | App/service stack | Native/managed runtime decision | Maintainer | Open |
| D-03 | Local inference engine | Approved ONNX/local runtime + model license | Maintainer | Open |
| D-04 | Stage A enforcement action | Overlay, close action, alert, or combination | Maintainer | Open |
| D-05 | IPC authentication | Named pipe ACL + token/SID validation | Maintainer | Open |
| D-06 | Audit retention window | e.g., 7 / 14 / 30 days rotating metadata | Maintainer | Open |
| D-07 | Admin recovery method | Safe admin override + offline uninstall path | Maintainer | Open |
