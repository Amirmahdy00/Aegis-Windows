# Aegis-Windows

**Windows Adult-Content Enforcement: Complete Stage A Desktop Structure (Fail-Closed)**

> **Status: Stage A v1 Desktop GUI + Background Monitoring Host (Fail-Closed)**  
> Both the native Windows Forms desktop app (`Aegis.DesktopGui.exe`) and the interactive console/CLI host (`Aegis.Desktop.exe`) are implemented on `main` (`net8.0` / `net8.0-windows`) with zero third-party dependencies in `src/`. Live visual enforcement intentionally **fails closed** until an approved local ONNX model is verified and Windows Graphics Capture (`GraphicsCaptureItem`) interop is validated on an interactive Windows desktop.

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

Config and metadata-only audit logs are stored under `%LOCALAPPDATA%\AegisWindows\`.

## Desktop GUI Tabs (`Aegis.DesktopGui`)
- **Status & Health:** **Start Monitoring** / **Pause Monitoring** (`PeriodicTimer` background loop), **Run Single Check**, active/inactive schedule state, fail-closed capture/model banners, and unsaved-data-loss warning.
- **Targets:** Live accessible process list, **Add Selected Target** (exact path + optional signer + confirmed opt-in single-process termination, never recursive tree kill), and **Remove Selected Target**.
- **Schedule:** Local wall-clock `[Start, End)` windows with timezone ID and weekday checkboxes.
- **Settings:** Edit, validate, and save placeholder thresholds, confirmation count, grace period, max frame age, queue capacity, and audit retention limits.
- **Audit & Privacy:** Read-only metadata-only audit viewer with **Prune Old Records** (zero frames, window titles, URLs, thumbnails, or embeddings).
- **Visible Tray Icon:** Shield icon reflecting live state (`Inactive` / `Active-Degraded` / `Fail-Closed`) with **Open** and **Exit** menu items.

## Key Docs
- `docs/local-model-setup.md` — How to pin and verify an approved local ONNX model (SHA-256)
- `docs/implementation-plan.md` — M0–M8 roadmap & blockers
- `docs/architecture.md`, `docs/threat-model.md`, `docs/privacy.md`, `docs/scheduling.md`, `docs/test-plan.md`
- `docs/model-card.md`, `docs/performance.md`, `docs/ci-setup.md`
- `docs/adr/0001`–`0003` — Accepted ADRs
- `third_party/NOTICES.md` — Zero third-party deps in `src/`
