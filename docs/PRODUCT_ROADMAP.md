# Aegis Windows — Product Scope and Development Roadmap

## 1. Product goal

Aegis Windows is a local-first adult-content protection tool for Windows applications.

The user chooses which applications are protected. While a selected application is the active foreground window, Aegis captures that window's visible content, classifies the images locally, and closes the selected application when adult content is confirmed with sufficient confidence.

The same protection path applies to browsers, media players, chat clients, image viewers, games, and other selected desktop applications. Aegis is not a browser-only blocker.

## 2. Non-negotiable behavior

1. **User-selected applications only.** Aegis must not inspect or close applications that the user has not selected.
2. **Foreground-only capture.** Capture only the visible window belonging to the selected foreground application. Do not continuously capture the whole desktop.
3. **Local inference.** Images are classified on the user's PC. No cloud service is required for core protection.
4. **No screenshot history.** Frames are transient inference inputs and are not saved by default. Logs must not contain screenshots, page contents, or browsing history.
5. **Evidence before action.** One uncertain frame must not close an application. Use confidence thresholds and consecutive-frame confirmation, with a safe response to uncertain results.
6. **Close the selected application.** When adult content is confirmed, close the owning selected application window/process. Never terminate unrelated applications or a broad process tree.
7. **Sleep when not needed.** No screenshot capture or model inference when no selected application is foreground, the window is unavailable, the user is locked/idle, or protection is disabled. Load the model lazily and release resources when the active protection session ends.
8. **Fail safely.** Capture/model errors must not cause unrelated apps to close. Report that protection is unavailable rather than guessing.

## 3. Explicit non-goals — do not add these to the product

These features are outside the agreed product and must not be added unless the product owner changes the scope:

- Domain or website blocklists, DNS interception, DoH/QUIC filtering, proxies, VPN detection, WFP filters, or firewall rules.
- URL-path, page-text, or network-traffic inspection.
- Browser extensions or browser-specific enforcement.
- Cloud classification, remote screenshot upload, browsing analytics, or content-history collection.
- A Windows Service, WMI process-event service, or service-to-UI Named Pipe architecture for the core protection loop.
- Always-on desktop recording, global keyboard hooks, keystroke collection, or broad process monitoring.

These items were removed from the current implementation because they do not deliver the selected-app screenshot-classification-and-close behavior.

## 4. Minimal architecture

### Aegis.UI
WPF settings application. It discovers installed desktop applications, supports search, lets the user choose protected executable paths, and writes settings to the current user's local profile.

### Aegis.Core
Shared settings model, input validation, selected-application matching, and later the classification/result/decision contracts. It must remain independent of UI and Windows Service code.

### Aegis.ActivityAgent
Unelevated per-user background process started at sign-in. It watches foreground-window changes, checks whether the foreground executable is selected, observes user-idle state, and becomes the owner of the future capture → inference → decision → close pipeline.

### Local settings
%LOCALAPPDATA%\Aegis\settings.json

Only selected executable paths and protection preferences belong here. No screenshot or browsing-content data belongs in this file.

There is deliberately no Windows Service in the core design. The Activity Agent runs in the same interactive user session as the apps it must capture and close.

## 5. Required implementation phases

### Phase 0 — Scope and safety contract
- [x] Define selected-app-only protection.
- [x] Define foreground-only, local-only, transient image handling.
- [x] Exclude domain/network blocking and Windows Service architecture.

### Phase 1 — Settings and active selected-app detection
- [x] Discover installed desktop applications and let the user search/select them.
- [x] Persist selected executable paths in the current user's local settings.
- [x] Start a lightweight Activity Agent in the user session.
- [x] Detect foreground-window changes and match the owning executable against the selected list.
- [ ] Validate start/stop/focus changes, minimized windows, user idle/lock, and settings changes in real Windows sessions.
- [ ] Add robust agent status, restart, and crash recovery.

### Phase 2 — Capture only the selected foreground window

Implementation added:
- [x] Use Windows Graphics Capture with HWND-targeted `CreateForWindow` rather than whole-desktop screenshots.
- [x] Capture the selected foreground window only, with BGRA8 frames and a 4K-class upper bound.
- [x] Stop the session when the window loses foreground authorization, is minimized/closed, the user becomes idle, or the selected-app settings no longer include it.
- [x] Keep frame data in a pooled in-memory buffer only; clear and return it immediately after synchronous frame consumers finish.
- [x] Sample according to protection intensity: Light 2.5 s, Balanced 1 s, Strict 0.5 s. Cursor capture is disabled.
- [x] Drain pending frame-pool entries and retain only the newest available frame before sampling, preventing stale-frame backlog.
- [x] Validate the actual Direct3D texture dimensions and mapped row pitch before copying only the valid `frame.ContentSize` rectangle; this avoids passing undefined texture padding to downstream processing.
- [x] Pair every successful Direct3D `Map` with `Unmap` in a `finally` block, including layout-validation and allocation failures.
- [x] Attach an advisory `possibly blank/protected` hint to sampled near-black frames. This is not a definitive protected-surface detector; downstream classification must treat the hint as non-actionable/Uncertain.
- [x] Apply a 15-second cooldown before recreating the capture session after a runtime Windows Graphics Capture/Direct3D frame failure, avoiding rapid repeated device/session creation.
- [x] Tag stop requests with their originating capture-session generation so delayed callbacks from an old window cannot stop a newer session.
- [x] Detect size changes from incoming capture frames and recreate the frame pool using the new `frame.ContentSize` before processing the resized surface.
- [x] Re-check foreground authorization after GPU readback and immediately before delivering a frame to a consumer.
- [x] Detect a stalled frame-arrival stream using successfully dequeued frames (not event callbacks alone), then schedule bounded capture-session recovery for silent failures after display/device/sleep transitions.
- [x] Use capped exponential retry backoff (15/30/60/120/240 seconds) for repeated capture/device failures, resetting the backoff only after a frame is successfully delivered.
- [x] Log hardware-to-WARP fallback and include the D3D11 device-removal HRESULT when a frame-processing COM failure occurs, without recording image content.
- [x] Route unexpected non-fatal WinRT/Direct3D frame and startup exceptions through the same fail-safe stop and capped recovery path; memory exhaustion and access-violation failures are not retried.
- [x] Distinguish transient device/API failures from unsupported or invalid capture targets; suppress repeated retries for a permanently unsupported HWND/PID/path until the target or local settings change.
- [x] Emit a privacy-safe Activity Agent diagnostic when a sampled frame is likely blank/protected; the hint remains advisory and non-actionable.

Remaining implementation/validation:
- [ ] Expose capture-quality and recovery status in the UI when the Phase 7 status surface is implemented.
- [ ] Validate mixed-DPI multi-monitor transitions, device removal, display changes, sleep/resume, and fresh D3D device/session recovery in Windows runtime sessions.
- [ ] Runtime validation of minimized windows, overlays, protected surfaces, and high-DPI displays (not run in this development step, per product-owner instruction).

Platform requirements: HWND-targeted `CreateForWindow` requires Windows 10 version 1903 (build 18362) or later. However, the supported `IsCursorCaptureEnabled` API for excluding the pointer was introduced in Windows 10 version 2004 (build 19041). To preserve the no-cursor-capture requirement, Aegis starts a capture session only on build 19041 or later; older systems fail safely without starting capture.

### Phase 3 — Local adult-content image classifier
- [ ] Benchmark suitable local image-classification models for adult/explicit content.
- [ ] Review model license, redistribution rights, CPU/RAM footprint, inference latency, and accuracy before choosing one.
- [ ] Run inference locally, with optional hardware acceleration only when available.
- [ ] Return Adult, NonAdult, or Uncertain with a confidence score.
- [ ] Build a representative, legally usable validation dataset and measure false-positive/false-negative behavior.
- [ ] Do not load the model until a selected app is active; release it after the active protection session ends.

### Phase 4 — Decision and confirmation engine
- [ ] Add a configurable confidence threshold for Light/Balanced/Strict intensity.
- [ ] Require consecutive positive observations or a short temporal confirmation window before acting.
- [ ] Treat uncertain results and inference failures as non-actionable.
- [ ] Add per-window cooldown/de-duplication so a single episode does not trigger repeated close actions.
- [ ] Unit-test threshold boundaries, repeated frames, uncertain results, and app switching.

### Phase 5 — Safe application closure
- [ ] Resolve the exact foreground top-level window and owning process.
- [ ] Send a graceful close request to that selected application's window first.
- [ ] Wait a bounded interval and verify the window/process closed.
- [ ] Use a narrowly scoped force-close fallback only for the verified selected executable and only when configured.
- [ ] Never close a different process, system component, or unselected application.
- [ ] Notify the user which selected application was closed and why, without storing the captured image.

### Phase 6 — Resource optimization and resilience
- [ ] Measure idle CPU/RAM, active capture CPU/RAM, inference latency, and wakeups.
- [ ] Keep polling/event handling dormant when no selected app is foreground.
- [ ] Load/unload the model on demand and cap capture/inference frequency.
- [ ] Handle multiple windows and multiple user sessions independently.
- [ ] Recover safely from agent/model crashes without leaving stale active state.

### Phase 7 — UI, installation, and release
- [ ] Show protection state, current selected-app activity, last decision, and clear error messages.
- [ ] Provide intensity, confirmation, and close-action preferences without exposing unnecessary technical complexity.
- [ ] Package a per-user installer and uninstaller; do not require a Windows Service or permanent administrator privileges.
- [ ] Add signed release artifacts, upgrade/rollback, and privacy documentation.
- [ ] Complete end-to-end testing on target Windows versions before asking the user to install.

## 6. Current implementation boundary

Implemented now:
- WPF application catalog, search, and selected-app UI.
- Local settings model/storage for selected executable paths.
- A user-session Activity Agent that detects the selected foreground window and starts a Windows Graphics Capture session for that HWND only.
- Intensity-based frame sampling, cursor exclusion, transient pooled BGRA8 buffers, capture-size/row-pitch guards, an advisory near-black frame-quality hint, and a bounded retry delay after runtime capture failures. Capture is suspended when foreground authorization is lost or the user becomes idle.
- Per-user install/uninstall scripts and CI packaging for the UI and Activity Agent.

Not implemented yet:
- Local adult-content model/inference.
- Confirmation/decision engine.
- Automatic application closing.

**Do not describe the current build as an adult-content blocker. Do not ask the user to install or test it until the capture → classifier → decision → close chain is implemented and passes end-to-end tests.**

## 7. Change-control rule

Before adding any feature, check it against Sections 1–3. If it does not help select an app, capture its foreground window, classify content locally, make a safe decision, or close the selected app, it is out of scope and should not be implemented.
