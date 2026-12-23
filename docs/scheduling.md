# Scheduling Specification

> **Status:** Planning-Only

## 1. Interval Semantics

All enforcement windows use **start-inclusive, end-exclusive** intervals:

$$[start,\; end) \iff start \le t < end$$

- At exact `start`, the window is **active**.
- At exact `end`, the window is **inactive**.
- Back-to-back windows such as `08:00–12:00` and `12:00–17:00` neither overlap nor leave a gap at `12:00`.
- A window where `start == end` is treated as **invalid** (or rejected by config validation) unless explicitly represented as an all-day boolean flag.

## 2. Local Wall-Clock Rules

Schedules are authored and evaluated in **local wall-clock time** using the active Windows system timezone rules:

- Example: `09:00–17:00` means 09:00 local time inclusive through 17:00 local time exclusive, regardless of whether Standard Time or Daylight Saving Time is active.
- **Overnight (midnight wrap-around) windows:** If `start > end` (e.g., `22:00–06:00`), the window spans from `22:00` on day $D$ to `06:00` on day $D+1$.

## 3. Daylight Saving Time (DST) Handling

### Spring-Forward Gap (Non-Existent Local Time)
When local clocks jump forward (e.g., `02:00 → 03:00`):
- A scheduled `start` inside the skipped gap shifts **forward** to the first valid instant after the gap (`03:00`).
- A scheduled `end` inside the skipped gap shifts **forward** to the first valid instant after the gap (`03:00`), preventing negative-duration windows.
- If adjustment collapses a same-day window such that `effective_start >= effective_end`, that occurrence is skipped and logged as a `schedule_dst_skip` metadata event.

### Fall-Back Fold (Ambiguous Local Time)
When local clocks repeat an hour (e.g., `01:00–02:00` occurs twice):
- Resolve ambiguous `start` times to the **first occurrence** (earlier UTC instant / DST offset).
- Resolve ambiguous `end` times to the **first occurrence** unless policy explicitly requires extending through the repeated hour (documenting the choice per rule keeps behavior deterministic and testable).
- Never double-trigger identical one-shot transition events during a fold.

## 4. Timezone & Clock-Change Behavior

- Subscribe to system timezone and clock-change notifications.
- Re-evaluate active windows immediately on resume from sleep/hibernate, timezone change, or abrupt system clock jump.
- Record clock-jump anomalies as metadata-only events (`clock_jump_detected`).

## 5. Edge Cases to Test (See `docs/test-plan.md` V3)

- Exact boundary at `start - 1s`, `start`, `end - 1s`, `end`.
- Back-to-back adjacent windows at shared boundary.
- Midnight wrap-around across week boundaries (Sunday → Monday).
- Spring-forward gap start, end, and full containment.
- Fall-back ambiguous start and end.
- Sleep/resume spanning a window boundary.
