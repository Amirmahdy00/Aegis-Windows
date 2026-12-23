# Installation, Upgrade, Rollback & Recovery Plan

> **Status:** Planning-Only

## 1. Installation (Clean Machine)

1. Verify target Windows version and prerequisites (locked in M0 decision `D-01`).
2. Run installer with Administrator privileges (explicit UAC prompt).
3. Create least-privilege directories with strict ACLs:
   - Program binaries (read-only for standard users)
   - Configuration store (owned/protected by Stage B service / admin)
   - Metadata audit store (size-capped, rotating, metadata-only)
4. Register Stage B Windows service (if enabled) with bounded restart policy.
5. Validate initial configuration schema and run post-install health check.
6. Confirm normal daily operation requires **only** a Standard User account.

## 2. Upgrade (Version N → N+1)

1. Back up current validated configuration (`config.bak`) and record installed version metadata.
2. Stop active Stage A/B workers cleanly inside a bounded timeout.
3. Stage new version files into a temporary directory and verify integrity/signatures before swap.
4. Apply versioned configuration migration (never mutate the only copy in place).
5. Start upgraded service/workers and execute post-upgrade smoke check (health + schedule evaluation + IPC auth).
6. Retain previous version rollback artifacts until post-upgrade check succeeds.

## 3. Rollback (Failed Upgrade)

Rollback triggers automatically (or via admin command) if staging verification, migration, or post-upgrade health check fails:

1. Stop failing N+1 service/workers.
2. Restore version N binaries and `config.bak`.
3. Restart version N and confirm health check passes.
4. Emit metadata-only `upgrade_rollback` event with opaque error code.
5. Leave zero raw media artifacts and preserve audit metadata integrity.

## 4. Admin Recovery Plan

If a device enters a degraded state (corrupt config, failed upgrade, or unintended lockout):

1. **Authorized Admin Override:** Run the documented recovery command/mode from an elevated Administrator session to pause enforcement, inspect metadata health logs, or reset configuration to safe defaults.
2. **Corrupt Config Recovery:** Replace active config with the latest verified backup or regenerate default inactive-safe config.
3. **Clean Uninstall:** Stop and unregister service, remove binaries and scheduled hooks, and offer explicit opt-in/out for removing metadata audit logs.
4. **Windows Safe Mode Notice:** Because local Administrators and Safe Mode remain outside the software tamper boundary, physical/admin owners always retain an OS-level recovery escape hatch.
