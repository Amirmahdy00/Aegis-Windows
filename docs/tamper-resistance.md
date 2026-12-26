# Tamper, Stop & Uninstall Resistance (`lite` branch)

`Aegis-Windows` on the `lite` branch (using the local `320n` ONNX model) uses **transparent, non-malware Windows friction and reliability layers**. It intentionally includes **no kernel drivers, no stealth/process hiding, no credential theft, and no claims of administrator-proof protection**.

## Layers Implemented

1. **In-App Time-Lock & Cooldown (`src/Policy/TamperGuard.cs`, wired into `MainForm.cs`)**
   - During an active schedule window, Pause, Exit/Quit (excluding OS shutdown/Task Manager close), target removal, and schedule-loosening edits are rejected fail-closed in both the UI and policy layer.
   - Delayed-change requests are persisted cleanly as metadata-only state in `tamper-guard.json` (no raw media or window content).

2. **Transparent Watchdog Service (`src/WatchdogService/`)**
   - `Aegis.WatchdogService` is a lightweight .NET 8 Windows Service reusing `AgentWatchdog` and `HeartbeatFileStore` from `Aegis.SessionAgent`.
   - `MonitoringHost` writes metadata-only `heartbeat.json` records each tick (`ProcessId`, `LastHeartbeatUtc`, `ScheduleActive`, `ActiveWindowId`, `Version`).
   - If `ScheduleActive == true` and the desktop agent process is absent or its heartbeat is stale beyond timeout (default `15s`), the service relaunches `Aegis.DesktopGui.exe` with bounded limits (max `5` restarts per `10` minutes, exponential backoff `5s` → `60s`) to prevent crash loops.
   - **Session 0 → Interactive Console Session relaunch:** Because Windows Services run in isolated Session 0, `InteractiveProcessLauncher` uses Win32 `WTSGetActiveConsoleSessionId`, `WTSQueryUserToken`, `DuplicateTokenEx`, `CreateEnvironmentBlock`, and `CreateProcessAsUserW` (`winsta0\default`) to start the desktop UI in the active user's desktop session rather than hiding/crashing in Session 0. If no console session is active, it safely skips launch and retries later.
   - Supports `--console` diagnostic mode for testing outside SCM.

3. **Service Recovery & NTFS ACL Hardening (`packaging/Install-AegisService.ps1`)**
   - Registers `AegisWindowsLiteWatchdog` with standard Windows Service Recovery (`sc.exe failure`: restart after `5s`, `15s`, `60s`, resetting after 24 hours).
   - With `-ApplyHardenedAcls`, sets `icacls` permissions on the install and policy directories to `SYSTEM` and `Administrators` Full Control, and `Standard Users` Read & Execute only.

4. **Active-Window Uninstall Guard (`packaging/Uninstall-Guard.ps1` & `packaging/AegisWindows.iss`)**
   - Checks `heartbeat.json` during uninstall to prevent accidental removal while an enforcement window is active (friction only, not admin-proof).

## Recommended Real-World Setup

1. Publish `src/WatchdogService/Aegis.WatchdogService.csproj` alongside `Aegis.DesktopGui.exe`.
2. From a **dedicated Administrator account**, run:
   ```powershell
   .\packaging\Install-AegisService.ps1 -ApplyHardenedAcls `
     -InstallDir "$env:ProgramFiles\AegisWindows" `
     -PolicyDir "$env:ProgramData\AegisWindows" `
     -HeartbeatPath "C:\Users\<DailyUser>\AppData\Local\AegisWindows\heartbeat.json"
   ```
   *(Pass `-HeartbeatPath` explicitly when running as `SYSTEM`, because Session 0's `%LOCALAPPDATA%` points to the SYSTEM profile rather than the daily user's profile.)*
3. Use Windows daily under a **Standard User** account so OS ACLs prevent stopping the service, modifying binaries, or changing the system clock.

## Honest Windows Boundaries

A local **Administrator**, **Safe Mode** boot, offline disk access, or physical access can always bypass software-level protections—stopping the service, deleting files, editing `heartbeat.json`, or uninstalling the application.

## Administrator Recovery / Uninstall Procedure

1. Sign in with the Administrator account and open an elevated PowerShell prompt.
2. Stop and remove the watchdog service:
   ```powershell
   .\packaging\Install-AegisService.ps1 -Uninstall
   ```
3. Wait until outside an active schedule window (or remove/rename `heartbeat.json` and `tamper-guard.json` as Administrator).
4. Close `Aegis.DesktopGui.exe` and uninstall normally through Windows Settings or the Inno Setup uninstaller.
