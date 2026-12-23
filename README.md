# Aegis-Windows

**Windows Adult-Content Enforcement: Complete Stage A Desktop Structure (Fail-Closed)**

> **Status: Stage A Desktop GUI + Interactive CLI Complete (Fail-Closed)**  
> Both the native Windows Forms desktop app (`Aegis.DesktopGui.exe`) and the interactive console/CLI host (`Aegis.Desktop.exe`) are implemented on `main` (`net8.0` / `net8.0-windows`). Live visual enforcement intentionally **fails closed** until an approved local ONNX model is verified and Windows Graphics Capture (`GraphicsCaptureItem`) interop is validated on an interactive Windows desktop.

## How to Download & Run on Windows

1. Open **Actions → Build** in this repository and select the latest successful run on `main`.
2. Download the artifact **`app-windows-x64`** and extract it.
3. Launch the **Desktop GUI**:
   ```text
   src\DesktopGui\bin\Release\net8.0-windows\Aegis.DesktopGui.exe
   ```
   *(Requires the .NET 8 Desktop Runtime on Windows.)*
4. Or launch the **Interactive Console / CLI**:
   ```text
   src\Desktop\bin\Release\net8.0\Aegis.Desktop.exe
   ```
   *(Double-clicking now opens an interactive menu instead of closing immediately.)*

Config and metadata-only audit logs are stored under `%LOCALAPPDATA%\AegisWindows\`.

## What's Inside `Aegis.DesktopGui`
- **Status & Health:** Active/inactive schedule state, fail-closed capture/model banners, unsaved-data-loss warning, and **Run Single Check**.
- **Targets:** Live accessible process list, **Add Selected Target** (exact path + optional signer + opt-in single-process termination, never recursive tree kill), and **Remove Selected Target**.
- **Schedule:** Local wall-clock `[Start, End)` windows with timezone ID and weekday checkboxes.
- **Audit & Privacy:** Read-only metadata-only audit viewer with **Prune Old Records**.
- **Visible Tray Icon:** Shield icon with **Open** and **Exit** menu items (never covert).

## Scope Locks
- Explicit user-selected targets only; exact process-instance verification (`PID` + creation time + normalized path + optional signer).
- No whole-desktop capture fallback, no frame persistence to disk, no cloud processing, no recursive process-tree kill.
- Metadata-only audit store (zero frames, window titles, URLs, thumbnails, or embeddings).
- Fail closed on missing model, stale frames, uninspectable capture, malformed config, or inactive schedule.
- No kernel drivers, stealth, or admin-proof claims.

## Key Docs
- `docs/implementation-plan.md` — M0–M8 roadmap & blockers
- `docs/architecture.md`, `docs/threat-model.md`, `docs/privacy.md`, `docs/scheduling.md`, `docs/test-plan.md`
- `docs/model-card.md`, `docs/performance.md`, `docs/ci-setup.md`
- `docs/adr/0001`–`0003` — Accepted ADRs
- `third_party/NOTICES.md` — Zero third-party deps in `src/`
