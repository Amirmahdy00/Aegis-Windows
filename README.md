# Aegis Windows

A standalone Windows implementation of Aegis, focused on local adult-content image detection in user-selected applications.

## Product goal

The user selects desktop applications. While one of those apps is the active foreground window, Aegis will capture that window, classify visible images locally, and close the selected application when adult content is confirmed with sufficient confidence.

The same protection path is intended for browsers and ordinary desktop applications. Aegis is not a domain blocker or a browser-only extension.

## Minimal architecture

- Aegis.UI: WPF application catalog, search, and protection settings.
- Aegis.Core: local settings model, validation, and selected-application matching.
- Aegis.ActivityAgent: lightweight per-user foreground-window monitor and selected-window capture owner. It captures only the authorized foreground HWND into transient memory; local classification, decisions, and application closure are still to come.
- Settings: %LOCALAPPDATA%\Aegis\settings.json.

There is no Windows Service in the core design. The Activity Agent runs unelevated in the same Windows session as the selected applications.

## Current development status

- [x] WPF application catalog, search, and selected-app selection.
- [x] Local settings storage shared by the UI and Activity Agent.
- [x] Generic foreground selected-application detection (not browser-specific).
- [x] Pause active checks when another app is foreground or the user is idle.
- [x] Capture the selected foreground window through Windows Graphics Capture (HWND-targeted, transient in-memory frames only).
- [ ] Local adult-content image classifier.
- [ ] Confidence/temporal confirmation and decision engine.
- [ ] Graceful close and narrowly scoped force-close fallback.
- [ ] Resource optimization, resilience, and end-to-end target-PC tests.
- [ ] Final per-user installer and release packaging.

The current build can capture the selected foreground window into transient memory, but it does not yet classify adult content or close applications. It is an intermediate development build and is not ready for user testing.

## Development roadmap

The authoritative scope, exclusions, architecture, acceptance criteria, and phase order are in docs/PRODUCT_ROADMAP.md. All new work must follow that document.

## Building

GitHub Actions builds the WPF settings application and the per-user Activity Agent for win-x64 as self-contained applications, runs selected-application smoke tests, verifies the Activity Agent's settings startup, and uploads a development artifact.

The artifact is not a final product release. Do not install or test it until the screenshot capture, local classifier, decision engine, and application-close phases have passed end-to-end tests.

## Legacy installation cleanup

Older development builds installed an AegisProtection Windows Service under Program Files. If that older version is still installed, the one-time elevated cleanup script is:

~~~powershell
.\scripts\Remove-LegacyAegisService.ps1
~~~

The new architecture does not install or use that service.
