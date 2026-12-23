# ADR-0003: Stage A Foundation Before Optional Stage B Service

- **Status:** Accepted
- **Date:** 2026-12-23

## Context
Windows service elevation adds installation, ACL, IPC, and recovery complexity. At the same time, user-mode Windows software cannot defeat a local Administrator regardless of service design.

## Decision
Build and validate **Stage A** (per-user `SessionAgent`, policy/schedule/decision engines, privacy-safe audit) first. Isolate the optional **Stage B** control plane behind `src/PolicyService/PolicyServiceContract.cs` with least-privilege policy-state and health operations only—no privileged process-kill interface and no service installation in this phase.

## Consequences
- Lower risk and faster testability on standard user accounts.
- Clear separation of trust boundaries (TB-1) while staying honest about Windows Administrator limits.
