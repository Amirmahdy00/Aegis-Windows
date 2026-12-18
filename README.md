# Aegis Windows

A standalone Windows implementation of Aegis. This repository is independent from the Android application.

## Product decisions

- Protection scope: **Both** (selected Windows applications and system-level web/network protection)
- Protection intensity: **Balanced**
- Browser protection mode: **System-level**
- Processing model: local-first; no cloud dependency for core protection
- Build environment: GitHub Actions on Windows runners

## Architecture

- `Aegis.UI`: WPF desktop interface
- `Aegis.Core`: shared domain models and protection policy
- `Aegis.Service`: Windows background service and named-pipe endpoint
- `Aegis.ActivityAgent`: per-user foreground-browser activity detection prototype
- `ApplicationCatalog`: discovers installed applications
- `ProcessMonitor`: event-driven monitoring for selected executable paths
- `ServiceApplicationStore`: persists the service's selected executable paths under ProgramData

## Development status

- [x] Project skeleton and GitHub Actions build
- [x] Windows Service host and IPC foundation
- [x] WPF application shell
- [x] Installed application catalog and selection
- [x] UI-to-service selection synchronization
- [x] Event-driven selected-process monitoring
- [x] Detect selected applications already running when monitoring starts
- [x] Persist selected applications in service storage and restore them at service startup
- [x] Windows Service install, startup, recovery, control, and removal scripts
- [ ] Runtime verification of persistence across a service restart and Windows reboot
- [ ] Browser/system protection engine
- [ ] Local content blocking and exception handling
- [ ] Performance and resource-use validation
- [ ] Installer and release packaging

## Web protection architecture

The active-browser and domain-protection design is documented in [docs/WEB_PROTECTION_ARCHITECTURE.md](docs/WEB_PROTECTION_ARCHITECTURE.md). This is an architecture milestone only; browser activity detection and network enforcement are not implemented yet.

## Windows Service lifecycle

Build or publish the service on a Windows machine/runner. The service executable is expected at the published output path as `Aegis.Service.exe`.

Run PowerShell as Administrator:

```powershell
.\scripts\Install-AegisService.ps1 -ExecutablePath "C:\path\to\publish\Aegis.Service.exe"
```

The installer creates or updates the `AegisProtection` service, configures delayed automatic startup and recovery restarts, then starts it.

Control and inspect the service:

```powershell
.\scripts\Manage-AegisService.ps1 -Action Status
.\scripts\Manage-AegisService.ps1 -Action Start
.\scripts\Manage-AegisService.ps1 -Action Stop
.\scripts\Manage-AegisService.ps1 -Action Restart
```

Remove the service registration (does not delete the executable or saved application settings):

```powershell
.\scripts\Uninstall-AegisService.ps1
```

## Build

GitHub Actions builds the service and WPF application on Windows runners and uploads the build artifact. Local compilation is optional.
