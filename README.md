# Aegis Windows

A standalone Windows implementation of Aegis. This repository is independent from the Android application.

## Product decisions

- Protection scope: **Both** (selected Windows applications and system-level web/network protection)
- Protection intensity: **Balanced**
- Browser protection mode: **System-level**
- Processing model: local-first; no cloud dependency for core protection
- Build environment: GitHub Actions on Windows runners

## Architecture

- `Aegis.UI`: WPF desktop interface
- `Aegis.Core`: shared domain models and protection policy
- Planned: `Aegis.Service`, `Aegis.AppProtection`, `Aegis.WebProtection`, `Aegis.LocalAI`, `Aegis.Storage`

## Development status

**Milestone 1 — project skeleton and CI build**

The initial milestone establishes a buildable desktop shell and a separate core library. Protection features will be implemented in later milestones.

## Build locally (optional)

Requires the .NET 10 SDK and Windows.

```powershell
dotnet build src/Aegis.UI/Aegis.UI.csproj -c Release
```

The project is also built automatically by GitHub Actions. The workflow publishes a downloadable build artifact.
