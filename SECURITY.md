# Security Policy

## Reporting a Vulnerability

Please **do not** open public issues or pull requests for suspected security vulnerabilities, bypasses, or privacy leaks.

Instead, report vulnerabilities privately:

1. Use **GitHub Private Vulnerability Reporting** on this repository if enabled under the **Security** tab.
2. Otherwise, contact the repository owner (`@Amirmahdy00`) directly through a private channel and include:
   - Affected phase, document, or component
   - Threat boundary involved (Stage A, Stage B, scheduler, installer, or privacy/audit)
   - Reproduction steps or conceptual attack path
   - Suggested mitigation (optional)

Initial acknowledgment target: **72 hours** during active development.

## Scope Boundaries

### In Scope
- Bypassing Stage A policy enforcement under a standard (non-admin) Windows user account.
- Weak IPC authentication, privilege escalation, or ACL flaws in Stage B elevated components.
- Any path that persists captured frames, screenshots, raw URLs, or sensitive media payloads to disk or transmits them over the network.
- Scheduling bypasses caused by local timezone ambiguity, DST transitions, or interval boundary errors.
- Installer, upgrade, or rollback defects that leave enforcement broken or lock out authorized admin recovery.

### Out of Scope / Realistic Tamper Limits
Windows is a general-purpose OS where a local **Administrator** (or anyone with physical access, kernel/boot control, or Safe Mode access) fundamentally controls the machine:

- Defeating an active local Administrator who uninstalls services, disables drivers, or modifies system binaries.
- Defending against offline disk edits, live USB boots, or Safe Mode recovery by the device owner.
- Kernel-level rootkit defenses or anti-cheat-style invasive hooks.

See [`docs/threat-model.md`](docs/threat-model.md) for the full Stage A vs. Stage B resistance breakdown.

## Current Repository Status

This repository is currently **planning-only**. No executable code, binaries, model weights, or CI credentials should be committed here prior to M0 approval.
