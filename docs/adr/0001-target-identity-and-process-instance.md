# ADR-0001: Target Identity and Process-Instance Binding

- **Status:** Accepted
- **Date:** 2026-12-23

## Context
Process names and PIDs alone are unsafe on Windows: PIDs are reused after process exit, and lookalike executables can share the same display name from a different path.

## Decision
All discovery, inference binding, decision confirmation, and process-control actions must bind to a strong `ProcessInstanceId`:
- `ProcessId` (PID)
- `CreationTimeUtc`
- `NormalizedPath`
- Optional `SignerThumbprint` (required when configured on `TargetPolicy`)

Enforcement never acts on PID alone and never performs recursive process-tree termination by default.

## Consequences
- Prevents PID-reuse mis-targeting and same-name lookalike false matches.
- Any identity change during confirmation resets `DecisionEngine` evidence immediately.
