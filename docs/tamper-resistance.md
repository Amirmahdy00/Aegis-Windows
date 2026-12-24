# Tamper, Stop, and Uninstall Resistance (Branch `lite`)

Aegis-Windows Lite uses **clean, transparent, non-malware** defense-in-depth layers designed to prevent accidental or impulsive bypassing during active enforcement windows.

> **Important Honesty Note:** No user-mode Windows software can stop a **local Administrator**, **Safe Mode**, bootable recovery media, or physical access to the machine. These controls are **not** administrator-proof and intentionally contain **no** kernel drivers, **no** stealth/process hiding, and **no** malware-like persistence.

## Automatic Code-Level Enforcement (Built Into `lite`)

1. **In-App Time-Lock (`src/Policy/TamperGuard.cs`)**
   - During an active enforcement window, `TamperGuard.EvaluateAction(...)` rejects:
     - `PauseMonitoring`
     - `ExitApplication`
     - `RemoveTarget`
     - `LoosenSchedule` (detected via `TamperGuard.IsScheduleLoosening(...)`)
     - `DisableProtection`
     - `UninstallApplication`
   - Fails closed if schedule evaluation throws or persisted state is unreadable.
2. **Configurable Cooldown / Delayed Changes (`TamperGuard` + `TamperGuardStateStore`)**
   - Changes can be queued as metadata-only `PendingPolicyChange` records in `%LOCALAPPDATA%\AegisWindowsLite\tamper-state.json` (zero raw frames, titles, URLs, or embeddings).
   - Default cooldown is **24 hours** (configurable). A pending change can only apply once `nowUtc >= AppliesAtUtc` **and** outside an active enforcement window.
   - Canceling a pending change is always allowed.
3. **Transparent Heartbeat Watchdog (`src/SessionAgent/AgentWatchdog.cs`)**
   - Monitors a metadata-only `heartbeat.json` file and process liveness during active enforcement windows.
   - Automatically attempts to restart the agent if it stops unexpectedly or its heartbeat goes stale during an active window.
   - Uses **bounded restart limits** (`MaxRestartsPerWindow = 5` in a 10-minute rolling window) and **exponential backoff** (5s → 10s → 20s → 40s → 60s) to prevent crash loops.
   - Stops cleanly outside active enforcement windows.
4. **Active-Window Uninstall Guard (`packaging/Uninstall-Guard.ps1` + `packaging/AegisWindows.iss`)**
   - The Inno Setup `InitializeUninstall()` hook runs `Uninstall-Guard.ps1 -CheckOnly`.
   - If `heartbeat.json` reports an active enforcement window (or exists and is corrupt), uninstallation is blocked with an informative message.

## Optional One-Time Administrator Setup (Real-World Best Practice)

For the strongest practical Windows protection without kernel drivers:

1. **Separate Admin and Daily Accounts**
   - Install and configure Aegis-Windows Lite from a **dedicated Administrator account**.
   - Use a **Standard User account** for daily computing.
   - Windows OS permissions then prevent the Standard User from stopping services, editing `Program Files` binaries or protected policy files, or changing the system clock.
2. **Windows Service Recovery & Strict NTFS ACLs (`packaging/Install-AegisService.ps1`)**
   Run from an **elevated Administrator PowerShell** session:
   ```powershell
   .\packaging\Install-AegisService.ps1 `
     -BinaryPath "C:\Program Files\Aegis-Windows Lite\Aegis.PolicyService.exe" `
     -ApplyHardenedAcls
   ```
   This configures:
   - Standard Windows Service Recovery (`sc.exe failure` restarting after 5s, 15s, 60s with a 24h reset).
   - Strict NTFS ACLs (`icacls.exe /inheritance:r`) granting `SYSTEM` and `Administrators` Full Control, and **Standard Users Read & Execute only** on `C:\Program Files\Aegis-Windows Lite` and `C:\ProgramData\AegisWindowsLite`.

## Realistic Windows Boundaries

| Threat / Bypass Vector | Protected by Software Alone? | Protected by Standard User + ACLs? |
| --- | --- | --- |
| Clicking Pause / Exit / Remove during active window | Yes (`TamperGuard`) | Yes |
| Impulsive schedule loosening | Yes (cooldown required) | Yes |
| Accidental uninstall during active window | Yes (`Uninstall-Guard.ps1`) | Yes |
| Killing the user-mode agent process | Friction only (watchdog restarts with backoff) | Stronger if supervised by Admin-owned service |
| Editing `config.json` / `tamper-state.json` directly | Fail-closed on corruption | Yes if stored in Admin-only ACL directory |
| Changing the Windows system clock | Detected (`ClockJumpDetected`) | Yes (Standard User cannot change clock) |
| Local Administrator / Safe Mode / physical access | **No** | **No** (outside OS trust boundary) |

## Administrator Recovery Procedure

If you are locked out, need to upgrade, or encounter a broken configuration:

1. Sign in with your **Administrator** account (or open an elevated Administrator PowerShell prompt).
2. Stop and remove the optional Windows Service (if installed):
   ```powershell
   .\packaging\Install-AegisService.ps1 -Uninstall
   ```
3. Override the uninstall guard (if inside an active window):
   ```powershell
   .\packaging\Uninstall-Guard.ps1 -ForceAdminOverride
   ```
4. Uninstall Aegis-Windows Lite normally via **Settings → Apps → Installed apps** (or run the uninstaller).
5. If manual cleanup is needed after uninstalling, delete:
   - `%LOCALAPPDATA%\AegisWindowsLite\`
   - `C:\ProgramData\AegisWindowsLite\` (if created during hardened setup)
   - `C:\Program Files\Aegis-Windows Lite\` (if installed system-wide)
