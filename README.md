# Aegis-Windows

**Windows Adult-Content Enforcement: Implementation Plan and Stage A v1 Foundation**

> **Status: Stage A v1 Testable CLI Foundation (Fail-Closed)**  
> Core modules, unit tests, and a runnable `Aegis.Desktop` CLI host are implemented on `main` (`net8.0`). Live visual enforcement intentionally **fails closed** until an approved local ONNX model is verified and Windows Graphics Capture (`GraphicsCaptureItem`) interop is validated on an interactive Windows desktop.

## Running v1 (`Aegis.Desktop`)

### 1. Download from GitHub Actions (`build.yml`)
1. Open **Actions → Build** in this repository.
2. Select the latest successful run on `main`.
3. Download the artifact **`app-windows-x64`**.
4. Extract it and locate `src/Desktop/bin/Release/net8.0/Aegis.Desktop.exe` (requires the .NET 8 runtime on Windows).

### 2. CLI Commands
```powershell
.\Aegis.Desktop.exe --help
.\Aegis.Desktop.exe --status
.\Aegis.Desktop.exe --list-processes
.\Aegis.Desktop.exe --add-target --id browser --label "Browser" --path "C:\Path\To\app.exe"
.\Aegis.Desktop.exe --list-targets
.\Aegis.Desktop.exe --add-window --id workday --start 09:00 --end 17:00 --days Mon,Tue,Wed,Thu,Fri --tz "Central Standard Time"
.\Aegis.Desktop.exe --list-windows
.\Aegis.Desktop.exe --run
.\Aegis.Desktop.exe --audit --prune
```
Config and metadata-only audit logs are stored under `%LOCALAPPDATA%\AegisWindows\`.

## Scope Locks
- Explicit user-selected targets only; exact process-instance verification (`PID` + creation time + normalized path + optional signer).
- No whole-desktop capture fallback, no frame persistence to disk, no cloud processing, no recursive process-tree kill.
- Metadata-only audit store (zero frames, window titles, URLs, thumbnails, or embeddings).
- Fail closed on missing model, stale frames, uninspectable capture, malformed config, or inactive schedule.
- No kernel drivers, stealth, or admin-proof claims.

## Key Docs & Map
- `docs/implementation-plan.md` — M0–M8 roadmap and open blockers
- `docs/architecture.md` — Module inventory, data flow, trust boundaries
- `docs/threat-model.md` — Stage A vs. Stage B resistance & admin limits
- `docs/privacy.md` — Local inference & zero frame persistence rules
- `docs/scheduling.md` — Wall-clock `[start, end)` & DST rules
- `docs/test-plan.md` — V1–V9 binary acceptance matrix
- `docs/model-card.md` — Blocked/unverified local ONNX model template
- `docs/ci-setup.md` — Least-privilege CI workflow notes
- `docs/adr/` — Accepted architecture decision records (`0001`–`0003`)
- `third_party/NOTICES.md` — Dependency & license notices (zero third-party deps in `src/`)
