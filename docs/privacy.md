# Privacy Design

> **Status:** Planning-Only

## 1. Privacy Commitments

Aegis-Windows is designed around data minimization from first principles:

1. **Local-only inference:** Visual classification executes entirely on the local Windows device. No frames, thumbnails, or raw URLs are sent to any cloud service.
2. **Zero frame persistence:** Captured image buffers remain strictly in volatile RAM for the minimum duration needed to score, then are immediately released/cleared.
3. **No raw media in crash dumps or logs:** Diagnostic handlers and error logs must never serialize frame buffers, pixel arrays, OCR text, or clipboard contents.
4. **Metadata-only audit:** Persistent audit logs store only minimal operational records needed for verification, debugging, and accountability.

## 2. Allowed vs. Prohibited Data

### Allowed (Metadata-Only Audit)
- UTC timestamp and local wall-clock offset at event time
- Event type (e.g., `schedule_enter`, `schedule_exit`, `policy_action`, `service_restart`, `config_reload`, `error`)
- Policy rule ID / profile identifier
- Discrete action taken (e.g., `notify`, `block_action`, `cooldown_start`)
- Coarse confidence bucket (e.g., `low`, `medium`, `high`)
- Process/module version and opaque error code

### Prohibited
- Screenshots, frame captures, thumbnails, or cropped regions
- Raw pixel buffers, embeddings, or reversible image hashes stored to disk
- Full browser URLs, page titles, search queries, or window title text containing sensitive context
- Keystrokes, clipboard contents, or audio captures
- Unapproved outbound telemetry or device fingerprinting

## 3. Data Lifecycle & Retention

- **Volatile RAM:** Buffer allocated → scored → zeroed/released immediately after inference.
- **Persistent Metadata Logs:** Rotating local files/store capped by size and retention window (final default approved in M0 decision `D-06`, e.g., 7–30 days).
- **Purge on Uninstall:** Standard uninstall cleanly removes temporary state and offers an explicit option to remove audit metadata.
- **User Inspection:** Local audit metadata remains readable by the authorized owner/admin with no hidden shadow logs.
