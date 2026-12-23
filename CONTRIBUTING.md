# Contributing to Aegis-Windows

Thank you for contributing to Aegis-Windows. This repository is currently in a **planning-only** phase; all contributions must follow the workflow and safety guardrails below.

## Workflow

1. **Check M0 gates & open issues:** Align changes with an existing milestone issue (`M0`–`M8`).
2. **Keep changes scoped:** One logical documentation change or approved task per branch and pull request.
3. **Use the PR template:** Complete the scope, test/verification, privacy, and rollback checklist in `.github/PULL_REQUEST_TEMPLATE.md`.
4. **Update related docs:** If a change alters scheduling, trust boundaries, privacy guarantees, or recovery steps, update the matching file under `docs/` in the same PR.

## Stop Conditions

Stop and open a decision issue before proceeding if any of the following occur:

- Adding application source code, compiled binaries, or model weights before M0 approval.
- Introducing any unapproved third-party dependency, telemetry SDK, or cloud API call.
- Any proposal that writes screenshots, video frames, or raw browsing content to disk.
- Any change claiming immunity against local Windows Administrators or physical access.
- Embedding secrets, signing keys, tokens, or CI credentials in commits or docs.

## Privacy & Security Rules

- **Zero frame persistence:** Design all data paths to process visual buffers strictly in memory and zero/release them immediately after scoring.
- **Metadata-only logs:** Audit entries may contain timestamp, rule ID, action taken, confidence bucket, and status—never images, OCR text dumps, or full media payloads.
- **Least privilege:** Separate standard-user UI/UX components from elevated service components with explicit, authenticated IPC.
- **Realistic claims:** Document tamper limits honestly rather than overstating resistance.

## Commit & Documentation Style

- Write clear, concise Markdown using imperative commit messages (e.g., `docs: clarify DST fall-back rule`).
- Prefer explicit tables and binary acceptance checks over ambiguous requirements.
