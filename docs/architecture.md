# Architecture Blueprint

> **Status:** Planning-Only (No implementation code committed)

## 1. Module Inventory

| Module | Privilege Level | Responsibility |
| --- | --- | --- |
| **Capture Adapter** | User session | Acquires transient visual buffers strictly in memory inside active schedule windows. |
| **Inference Worker** | Sandboxed / Low-privilege | Runs approved local model on transient buffers; outputs numeric score + category label; releases buffer immediately. |
| **Policy & Debounce Engine** | Core logic | Combines scores, hysteresis thresholds, cooldowns, and exception rules into an enforcement decision. |
| **Schedule Evaluator** | Core logic | Evaluates local wall-clock `[start, end)` intervals with explicit DST handling. |
| **Stage A Enforcement & UI** | Standard user | Presents status, schedule visibility, and user-session enforcement actions. |
| **Stage B Guardian Service** | Elevated Windows service | Monitors component health, enforces ACLs, handles authenticated IPC, logs tamper metadata. |
| **Metadata Audit Store** | Restricted local store | Persists metadata-only structured events with rotation and retention limits. |
| **Installer / Recovery Tool** | Admin (install/recover only) | Handles install, atomic upgrade, config migration, rollback, and authorized recovery. |

## 2. High-Level Flow

```text
[Local Clock] ──► [Schedule Evaluator: [start, end) + DST]
                        │ (active window)
                        ▼
[Transient Capture Buffer (RAM only)]
                        │
                        ▼
[Local Inference Worker] ──► drops buffer immediately
                        │ (score + class only)
                        ▼
[Policy & Debounce Engine] ──► [Metadata Audit Store]
                        │ (action decision)
                        ▼
[Stage A Action / UI] ◄── Authenticated IPC ──► [Stage B Service]
```

## 3. Trust Boundaries

1. **TB-1: User Session vs. Elevated Service (Stage A ↔ Stage B)**
   - Standard-user UI processes are treated as **untrusted** by the elevated service.
   - All IPC commands must validate caller identity (SID/ACL), message schema, and allowed state transitions.
2. **TB-2: Volatile Media Memory vs. Persistent Storage**
   - Captured visual buffers exist solely inside volatile RAM of the capture/inference path.
   - Crossing into persistent storage is strictly restricted to numeric/categorical metadata.
3. **TB-3: Local Machine vs. Network**
   - Default posture is zero outbound network communication for inference or auditing.
   - Any future update check must be explicitly approved and separated from enforcement telemetry.
4. **TB-4: Application vs. Local Administrator**
   - A local Windows Administrator sits **outside** the enforceable tamper boundary. Elevated credentials can always inspect, pause, or remove user-mode services.

## 4. Failure Modes & Safe Defaults

- **Inference crash / OOM:** Log metadata error event, fail safely without writing crash dumps containing raw frame buffers, and apply bounded backoff restart.
- **Corrupt config:** Refuse unsafe partial state, preserve backup config, alert admin recovery path.
- **Clock jump / timezone change:** Re-evaluate active schedule immediately against current local wall-clock time.
