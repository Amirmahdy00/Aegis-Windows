# Aegis Windows — Product Scope and Development Roadmap

## 1. Product goal

Aegis Windows is a local-first adult-content protection tool for user-selected Windows applications.

While a selected application is the active foreground window, Aegis captures that window's visible content into transient memory, classifies it locally with ONNX Runtime, confirms sustained adult content across consecutive frames, and safely closes only that selected application.

## 2. Non-negotiable behavior

1. User-selected applications only.
2. Foreground-only capture (`HWND` via Windows Graphics Capture, cursor excluded, build 19041+).
3. 100% local CPU inference — no cloud calls or internet required.
4. No screenshot storage; transient buffers are zeroed after every frame.
5. Evidence before action: multi-frame consensus and confidence thresholds; `Uncertain` never closes an app.
6. Safe closing: identity-verified `WM_CLOSE` first, bounded wait, controlled `TerminateProcess` fallback only after re-checking authorization and kernel creation time.
7. Minimal idle usage: stop capture, unload ONNX model, and disable active polling when inactive, minimized, idle, or sleeping.
8. Fail safely on errors, missing models, or protected surfaces.

## 3. Explicit non-goals

Do not add: domain/DNS blocking, firewall/WFP filters, proxies, browser extensions, URL/page-text inspection, network monitoring, cloud AI, screenshot archiving, global screen recording, or Windows Services.

## 4. Minimal architecture

- `Aegis.UI`: WPF dashboard (apps catalog, recent actions log, intensity/startup settings, Agent & AI Engine status).
- `Aegis.Core`: settings, status/action stores, AI contract, and `ProtectionDecisionEngine`.
- `Aegis.ActivityAgent`: unelevated user-session monitor owning capture → ONNX inference → decision → safe close.
- Local data: `%LOCALAPPDATA%\Aegis\`.

## 5. Implementation status

### Phase 1 — Settings and active selected-app detection
- [x] Application catalog, search, selection, and local settings persistence.
- [x] User-session Activity Agent, foreground-window matching, idle/sleep/minimize handling.
- [ ] Runtime verification across multiple Windows sessions, minimize/maximize, and restart recovery.

### Phase 2 — Foreground window capture
- [x] Windows Graphics Capture + D3D11 (`CreateForWindow`), BGRA8, 4K cap, cursor exclusion (build 19041+).
- [x] DPI & multi-monitor tracking, `WM_DISPLAYCHANGE`, `GetWindowDisplayAffinity` protected-window handling.
- [x] Device-lost detection/recovery with capped backoff and WARP escalation, Sleep/Resume handling.
- [x] Stable in-memory frame consumer contract and UI health/quality reporting.
- [ ] Runtime verification on mixed-DPI, multi-monitor, DRM/protected windows, and sleep/resume transitions.

### Phase 3 — Local adult-content image classifier
- [x] Model selection: `Falconsai/nsfw_image_detection` ONNX (Apache-2.0, CPU via `Microsoft.ML.OnnxRuntime`).
- [x] Pure in-memory bilinear BGRA8 → RGB NCHW `[1, 3, 224, 224]` preprocessing and softmax output (`Adult` / `NonAdult` / `Uncertain`).
- [x] Lazy load on first valid frame, unload when inactive/idle/sleeping/disabled, zero buffer cleanup.
- [x] Graceful abstention when model file is missing or corrupt.
- [ ] Runtime benchmark and validation on real legally usable test media.

### Phase 4 — Decision and confirmation engine
- [x] `Light` (4 frames, ≥0.90, 30s cooldown), `Balanced` (3 frames, ≥0.80, 20s cooldown), `Strict` (2 frames, ≥0.72, 15s cooldown).
- [x] Uncertain/error/non-adult reset streaks; duplicate frame sequence protection; per-target cooldown.
- [ ] Unit tests and runtime threshold calibration.

### Phase 5 — Safe application closure
- [x] Re-verify protection enabled, selected list, HWND-to-PID ownership, image path, and kernel creation time.
- [x] Protect system and Aegis processes; send `WM_CLOSE` first with bounded wait, then identity-verified controlled force close if needed.
- [x] Privacy-safe local action log (`actions-log.json`, capped at 100 entries, no images/titles/URLs).
- [ ] Runtime end-to-end verification on browsers, media players, chat clients, games, and image viewers.

### Phase 6 — Resource optimization and resilience
- [x] Single reusable session-scoped capture buffer (eliminates repeated 8–33 MB LOH allocations).
- [x] Contiguous single-copy fast path, smaller `QueryFullProcessImageName` buffer, removal of redundant `Process.GetProcessById`.
- [x] Battery and Battery Saver adaptive sampling/timer intervals (`GetSystemPowerStatus`).
- [x] Non-blocking cleanup on active→idle transitions and immediate model/buffer release.
- [ ] Runtime CPU/RAM/battery measurement on target PCs.

### Phase 7 — UI, installation, and release
- [x] Completed dashboard with Activity Agent, Local AI Engine, Protection Profile cards, Recent Actions tab, Settings & Privacy tab, and HKCU Run auto-start toggle.
- [x] Fixed installed `ActivityAgent` sibling-path lookup for auto-start.
- [x] Upgraded per-user `Install-Aegis.ps1` and `Uninstall-Aegis.ps1` with optional `-ModelPath`, `-NoStart`, `-RemoveModel`, `-RemoveUserData`, and HKCU Apps & Features registration.
- [x] Added `docs/PRIVACY.md` and updated `README.md`.
- [ ] Code signing, release tagging, and end-to-end validation on target Windows 10/11 machines.
