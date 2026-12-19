# Aegis Windows — Privacy and Local Processing Guarantees

Aegis Windows is designed so that all monitoring, image capture, AI inference, and enforcement decisions stay strictly on the user's device.

## Core guarantees

- **Selected applications only:** Aegis monitors only executable paths explicitly selected by the user. Unselected applications are never captured or closed.
- **Foreground window only:** Capture targets the active foreground top-level window handle (`HWND`) via Windows Graphics Capture. Aegis does not record the entire desktop.
- **Cursor excluded:** Capture requires Windows 10 version 2004 (build 19041) or later so `IsCursorCaptureEnabled = false` is enforced.
- **100% local AI inference:** Adult-content classification runs offline on CPU via ONNX Runtime (`Falconsai/nsfw_image_detection`, Apache-2.0). No internet connection or cloud API is required or called.
- **No screenshot storage:** Captured frames exist only in transient RAM buffers (one session-scoped copy buffer and one classifier tensor buffer). Both are zeroed immediately after each frame and released when inactive.
- **Fail-safe uncertainty:** Capture errors, protected windows (`WDA_MONITOR` / `WDA_EXCLUDEFROMCAPTURE`), blank/transparent frames, missing models, and low-margin predictions are treated as `Uncertain` and never trigger application closure.
- **Idle release:** When no selected application is foreground, the window is minimized, the user is idle (>60s), or Windows enters sleep, capture stops and the ONNX model is unloaded from memory.
- **No Windows Service:** The Activity Agent runs unelevated inside the user's interactive session.

## What is stored locally

All local files live under `%LOCALAPPDATA%\Aegis\`:

| File | Contents | Excluded |
| :--- | :--- | :--- |
| `settings.json` | Selected executable paths, protection enabled flag, intensity (`Light`/`Balanced`/`Strict`). | No images, URLs, or history. |
| `agent-status.json` | Current capture/AI health state, active executable file name only, resolution, DPI, aggregate frame counts, short diagnostic message. | No screenshots, full user paths, or window titles. |
| `actions-log.json` | Up to 100 entries with timestamp, executable file name only, close outcome, intensity, frame count, average confidence, and reason summary. | No screenshots, URLs, page content, or window titles. |
| `models\nsfw_image_detection.onnx` | Optional user-supplied offline ONNX model file (never downloaded automatically by Aegis). | No user data. |

## What Aegis intentionally does NOT include

Aegis does not implement domain/DNS blocking, firewall/WFP filters, browser extensions, URL/page-text inspection, network traffic monitoring, cloud uploads, global screen recording, keystroke capture, or Windows Services.
