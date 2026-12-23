## Scope

- Related milestone/issue: `#`
- Change type:
  - [ ] Planning / Documentation (`docs/`, root docs, templates)
  - [ ] Design Decision (M0 gate)
  - [ ] Other (explain below)

## Scope Check

- [ ] No application source code, binaries, or model weights added prior to M0 approval.
- [ ] No unapproved dependencies, telemetry SDKs, or cloud APIs introduced.
- [ ] No secrets, tokens, signing keys, or CI credentials included.
- [ ] Does not alter `Amirmahdy00/Aegis` or other unrelated repositories.

## Verification & Tests

- [ ] Documentation cross-links and formatting verified.
- [ ] Acceptance checks affected (check all that apply):
  - [ ] V1 (Local inference)
  - [ ] V2 (Detection & debounce)
  - [ ] V3 (Scheduling & DST)
  - [ ] V4 (Zero frame persistence)
  - [ ] V5 (Stage A UX)
  - [ ] V6 (Stage B service & IPC)
  - [ ] V7 (Metadata-only audit)
  - [ ] V8 (Install / upgrade / rollback / recovery)
  - [ ] V9 (Docs & repo hygiene)

## Privacy & Security

- [ ] Preserves local-only inference and zero frame persistence.
- [ ] Logs/audit changes remain strictly metadata-only.
- [ ] Threat model claims stay honest about Windows Administrator limits.

## Rollback Plan

- Describe how to revert this change cleanly (e.g., `git revert <commit>` or config rollback step):
