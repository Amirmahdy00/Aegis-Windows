# CI Setup (`.github/workflows/ci.yml`)

## Why Not Pushed Automatically
The connected GitHub MCP Server returned `403 Forbidden` (`TOOL_AGENT_CONSENT_MISSING`) when attempting to push `.github/workflows/ci.yml`. GitHub requires the `workflow` OAuth scope to create or modify files under `.github/workflows/`.

## One-Step Setup
Create `.github/workflows/ci.yml` directly in GitHub (or locally with `git push` using a token that has the `workflow` scope) with the exact least-privilege configuration below:

```yaml
name: CI

on:
  push:
    branches: [ "main" ]
  pull_request:
    branches: [ "main" ]

permissions:
  contents: read

jobs:
  build-and-test:
    runs-on: windows-latest
    steps:
      - name: Checkout repository
        uses: actions/checkout@v4

      - name: Setup .NET 8 SDK
        uses: actions/setup-dotnet@v4
        with:
          dotnet-version: "8.0.x"

      - name: Restore dependencies
        run: dotnet restore AegisWindows.sln

      - name: Build solution
        run: dotnet build AegisWindows.sln --no-restore --configuration Release

      - name: Run unit tests
        run: dotnet test AegisWindows.sln --no-build --configuration Release --verbosity normal
```

This workflow requests only `contents: read`, uses no secrets, and uploads no sensitive artifacts.
