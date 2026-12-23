# Test Plan & V1–V9 Acceptance Matrix

> **Status:** Planning-Only

## 1. Purpose

This document defines the binary (**PASS / FAIL**) acceptance checks required before any release milestone (`M8`). No subjective "mostly works" outcomes are permitted.

## 2. V1–V9 Binary Acceptance Checks

| ID | Check Name | Pass Criteria | Fail Criteria | Primary Phase |
| --- | --- | --- | --- | --- |
| **V1** | Local Inference Execution | Classification runs 100% on-device with outbound network blocked/offline. | Fails offline or attempts any remote inference call. | M3, M8 |
| **V2** | Detection & Debounce Behavior | Known synthetic test triggers meet configured threshold & hysteresis without flapping. | Misses deterministic trigger or fires prematurely on single noisy frame. | M3, M4, M8 |
| **V3** | Scheduling & DST Correctness | All `[start, end)`, overnight wrap, adjacent window, spring-forward, and fall-back boundary tests pass. | Any off-by-one boundary error, skipped valid window, or double-fire. | M2, M8 |
| **V4** | Zero Frame Persistence | Disk/temp/log/crash-dump inspection after test run finds zero images, frames, or raw media buffers. | Any frame, thumbnail, or raw pixel artifact written to disk. | M3, M6, M8 |
| **V5** | Stage A Standard-User Flow | Enforcement action, cooldown, and status UI operate reliably under a standard (non-admin) account. | Requires admin for normal use, hangs, or leaves inconsistent state. | M4, M8 |
| **V6** | Stage B Service & IPC Hardening | Unauthorized IPC calls are rejected; killing worker triggers bounded restart and tamper metadata log. | Standard user can spoof privileged IPC or permanently stop service. | M5, M8 |
| **V7** | Metadata-Only Audit & Retention | Logs contain only allowlisted metadata fields and enforce configured rotation/expiry limits. | Sensitive text/URL/media appears in logs or logs grow unbounded. | M6, M8 |
| **V8** | Install, Upgrade, Rollback & Recovery | Clean install, N→N+1 upgrade, forced rollback, and admin recovery each complete cleanly with valid config. | Broken state, orphaned service, lost config, or unrecoverable lockout. | M7, M8 |
| **V9** | Docs, Security & Repo Hygiene | Zero secrets, zero unapproved deps, accurate tamper limits in docs, all open M0 decisions closed. | Any secret/credential leaked, unapproved dep added, or misleading security claim. | M0, M8 |

## 3. Test Matrix Dimensions

| Dimension | Coverage Required |
| --- | --- |
| **Account Privileges** | Standard User (Stage A/B daily use) vs. Local Administrator (install/upgrade/recover) |
| **Network State** | Offline / air-gapped vs. online |
| **Time Conditions** | Normal day, midnight boundary, Sunday→Monday wrap, DST spring-forward, DST fall-back, sleep/resume |
| **Failure Injection** | Worker kill, corrupt config file, simulated upgrade abort, low-disk warning |
| **Privacy Audit** | Temp dir scan, log schema validation, crash-dump policy check, packet capture (zero media egress) |

## 4. Recording Evidence

During M8, attach sanitized evidence per check (V1–V9) to the release-gate issue. Never attach personal screenshots or real sensitive media to GitHub issues or PRs; use synthetic test fixtures only.
