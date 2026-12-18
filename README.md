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
- [x] UI-to-service selection synchronization through a shared Named Pipe client with bounded request timeouts
- [x] Application list search by display name or executable path using a shared Named Pipe client that keeps the pipe open until both stream wrappers are disposed
- [x] Application list search by display name or executable path
- [x] Event-driven selected-process monitoring
- [x] Detect selected applications already running when monitoring starts
- [x] Persist selected applications in service storage and restore them at service startup
- [x] Windows Service install, startup, recovery, control, and removal scripts
- [x] Activity Agent reports foreground browser state to the service over named-pipe IPC
- [x] Service verifies the installed agent path and browser process/session identity
- [x] Service expires stale browser activity state when an agent stops heartbeating
- [x] Browser catalog reads registered Windows StartMenuInternet entries and common browser App Paths / install locations, including per-user Google Chrome installations
- [x] Smoke tests cover quoted/unquoted registry commands, invalid commands, and browser executable metadata
- [ ] Runtime verification of persistence across a service restart and Windows reboot
- [ ] Runtime verification of browser activity IPC and multi-session behavior
- [ ] Runtime verification of browser detection across installed browsers and interactive sessions
- [x] Best-effort detection of unregistered portable browsers using executable metadata (not guaranteed when metadata is missing or generic)
- [x] Exclude known WebView and remote-desktop helper binaries from metadata-based browser recognition
- [x] Reduce idle browser activity checks to a 10-second interval after the user idle threshold
- [x] Local domain policy evaluation foundation with domain/subdomain matching, allow exceptions, and application-scoped rules
- [x] Authenticated UI-to-service IPC for reading, saving, and evaluating local domain rules (evaluation only; no traffic enforcement)
- [ ] Browser/system protection engine
- [ ] Local content blocking and exception handling
- [ ] Performance and resource-use validation
- [ ] Installer and release packaging

## Web protection architecture

The active-browser and domain-protection design is documented in [docs/WEB_PROTECTION_ARCHITECTURE.md](docs/WEB_PROTECTION_ARCHITECTURE.md). The foreground-browser activity prototype, service IPC, sender/process validation, stale-state expiry, and discovery of Windows-registered browsers and best-effort executable-metadata recognition for unregistered browsers are implemented. Runtime verification remains open. Local domain policy rules are persisted under ProgramData and loaded by the service in EvaluationOnly mode. Network/domain enforcement is not implemented yet.

## Windows Service lifecycle

Download and extract the `Aegis-Windows-publish` artifact from GitHub Actions. Its `artifacts/publish` directory contains the separate `Aegis.Service`, `Aegis.UI`, and `Aegis.ActivityAgent` publish folders.

Run PowerShell as Administrator from the extracted artifact directory:

```powershell
.\scripts\Install-AegisService.ps1 -PublishRoot ".\artifacts\publish"
```

The installer copies all three components under `%ProgramFiles%\Aegis`, creates or updates the `AegisProtection` service, configures delayed automatic startup and recovery restarts, and registers the unelevated Activity Agent to start at each user's next Windows sign-in. The Agent communicates browser activity state only; it does not yet enforce domain blocking.

Run the Windows runtime IPC checks from an elevated PowerShell session after installation:

```powershell
.\\scripts\\Test-AegisRuntime.ps1
```

The check verifies service startup, the read-only status command, rejection of application-selection changes from an untrusted process, successful SET_APPS delivery from the installed Aegis UI executable, and recovery after an idle IPC client. GitHub Actions also runs this check on its Windows runner and removes the temporary service afterward.

Control and inspect the service:

```powershell
.\scripts\Manage-AegisService.ps1 -Action Status
.\scripts\Manage-AegisService.ps1 -Action Start
.\scripts\Manage-AegisService.ps1 -Action Stop
.\scripts\Manage-AegisService.ps1 -Action Restart
```

Remove the installed service, Activity Agent startup entry, and application binaries (saved settings under ProgramData are preserved):

```powershell
.\scripts\Uninstall-AegisService.ps1
```

## Build

GitHub Actions builds and publishes the Windows service, WPF UI, and Activity Agent for `win-x64` as self-contained applications, verifies their executable outputs, and uploads the deployable artifact. The publish output includes the .NET runtime required by these applications, so a separate .NET Desktop/ASP.NET runtime installation is not required on the target PC. Local compilation is optional.
