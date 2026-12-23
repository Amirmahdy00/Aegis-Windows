# Performance & Resource Budget Plan

> **Status:** Placeholder budgets (pending live Windows hardware benchmarking)

## Reference Hardware (Placeholder)
- **OS:** Windows 10 22H2 / Windows 11 23H2+ (x64)
- **CPU:** 4-core laptop/desktop CPU (baseline)
- **RAM:** 8 GB minimum
- **Inference Execution:** CPU-only baseline (`cpuThreadLimit_placeholder: 2` in `config/defaults.json`)

## V5 Budget Placeholders (Unverified)

| Metric | Idle (Outside Window) | 1 Active Target | Multi-Target (Placeholder) |
| --- | --- | --- | --- |
| Capture Activity | **Stopped (0 FPS)** | 1 frame / `1500 ms` placeholder | Capped via shared bounded queue |
| Queue Depth | `0` | `<= 4` (drop-oldest) | `<= 4` (drop-oldest) |
| CPU Overhead | Negligible | `TBD` (target bounded) | `TBD` (bounded by thread limit) |
| Disk I/O (Frames) | **0 bytes** | **0 bytes** | **0 bytes** |
| Disk I/O (Audit) | Metadata-only | Metadata-only, rotated | Metadata-only, rotated |

## Benchmark Methodology
1. **Idle scenario:** Outside schedule window; verify capture adapter is stopped and queue is empty.
2. **Single-target scenario:** Measure latency, CPU%, RSS memory, and dropped-frame counter on synthetic frames.
3. **Multi-target saturation scenario:** Confirm `BoundedDropOldestQueue` caps memory and never stalls the UI/orchestrator.
4. **Long-duration stability:** Confirm zero unbounded growth in RAM, handles, or metadata audit file size.
