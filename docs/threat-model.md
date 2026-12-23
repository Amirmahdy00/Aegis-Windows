# Threat Model

> **Status:** Planning-Only

## 1. Security Goals

- Reliably enforce configured schedules and policy actions under normal and standard-user operation.
- Prevent unauthorized persistence or exfiltration of visual content.
- Provide honest, testable resistance expectations without security theater.

## 2. Adversary Tiers

| Tier | Capabilities | In Scope? |
| --- | --- | --- |
| **T1 — Casual / Standard User** | Uses standard Windows account, closes UI windows, kills user-session processes, changes app preferences. | **Yes (Stage A + Stage B)** |
| **T2 — Persistent Non-Admin** | Edits user-writable files, spoofs IPC requests, tampers with user-level scheduled tasks or startup entries. | **Yes (Stage B)** |
| **T3 — Local Administrator** | Installs/removes services, modifies ACLs, edits system binaries, runs elevated PowerShell/Task Manager. | **Limited (detection/friction only)** |
| **T4 — Physical / Offline / Kernel** | Safe Mode boot, live USB, BIOS/UEFI reset, offline disk editing, kernel debugger. | **Out of Scope** |

## 3. Stage A vs. Stage B Resistance

| Threat Vector | Stage A (Standard-User) | Stage B (Hardened Service) |
| --- | --- | --- |
| Closing UI / tray window | Resisted via minimal friction/relaunch | Service restarts/reports state via health monitor |
| Killing user-session worker | Vulnerable without watchdog | Detected and respawned by elevated service (bounded backoff) |
| Editing config files | Protected only by user profile | Restricted by service-owned ACLs |
| Spoofing IPC messages | N/A (single process) | Blocked by named-pipe ACLs + SID verification + strict schema |
| Disabling service | Requires admin | Requires admin (out of tamper boundary) |
| System clock tampering | Uses local wall-clock | Detects abrupt jumps & logs metadata event; OS time control remains with admin |
| Disk extraction of frames | Mitigated by zero frame persistence | Mitigated by zero frame persistence + dump hygiene |

## 4. Realistic Administrator Limits

Windows does **not** allow user-mode software to defeat a determined local Administrator. Aegis-Windows explicitly documents that:

- A user with full Administrator rights can stop services, change permissions, or uninstall the product.
- Kernel-mode anti-tamper drivers introduce disproportionate OS stability, signing, and security risks and are **not** part of the planned baseline.
- For stronger deterrence against self-bypass, pair Aegis-Windows with standard Windows account separation (daily-driver **Standard User** account + separate **Administrator** account).

## 5. Key Mitigations

- Strict separation between Stage A UI and Stage B service.
- Least-privilege ACLs on binaries, configs, and audit logs.
- No raw frames or screenshots written to disk, temp folders, or telemetry.
- Metadata-only tamper/restart logging so anomalies are visible without capturing private content.
