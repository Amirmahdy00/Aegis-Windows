# CI & Bundled Build Setup (`.github/workflows/build.yml`)

Because our GitHub token lacks the `workflow` OAuth scope, update `.github/workflows/build.yml` directly in GitHub with the YAML below. It uses `.NET 8`, runs all unit tests, publishes `Aegis.DesktopGui.exe`, automatically downloads the `Falconsai/nsfw_image_detection` INT8 `.onnx` model (Apache-2.0) into `artifacts/win-x64/models/` with a pinned SHA-256 `model-manifest.json` (relative path), and uploads a single portable artifact named **`app-windows-x64`**:

```yaml
name: Build

on:
  workflow_dispatch:
  push:
    branches: [ "main" ]

permissions:
  contents: read

jobs:
  build:
    runs-on: windows-latest
    steps:
      - uses: actions/checkout@v4

      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: "8.0.x"

      - run: dotnet restore AegisWindows.sln
      - run: dotnet build AegisWindows.sln -c Release --no-restore
      - run: dotnet test AegisWindows.sln -c Release --no-build

      - name: Publish portable app with bundled SHA-256-pinned ONNX model
        shell: pwsh
        run: ./packaging/publish-win-x64.ps1 -BundleModel:$true -OutputDir artifacts/win-x64

      - name: Upload bundled build output
        uses: actions/upload-artifact@v4
        with:
          name: app-windows-x64
          path: artifacts/win-x64/**
```

No `.onnx` weights are committed to Git history, no secrets are required, and no system services are installed.
