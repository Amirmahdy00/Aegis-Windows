# Third-Party Notices

## Production Code (`src/*`)

| Project | Package | Version | License | Provenance |
| --- | --- | --- | --- | --- |
| `Aegis.Inference` | `Microsoft.ML.OnnxRuntime` | `1.19.2` | MIT | Microsoft / NuGet.org (CPU execution provider only) |

All other production modules (`SharedContracts`, `Policy`, `Storage`, `Capture`, `ProcessControl`, `SessionAgent`, `PolicyService`, `Desktop`, `DesktopGui`) have **zero** third-party NuGet dependencies and rely solely on the .NET 8 BCL.

## Optional Local Model on Branch `lite` (Downloaded at Setup Time — Not Committed)

| Model | File | License | Provenance |
| --- | --- | --- | --- |
| `notAI-tech/NudeNet` v3 (YOLOv8n) | `nudenet/320n.onnx` (`12,150,158` bytes) | **AGPL-3.0** (repository `LICENSE` / `LICENSE.md`; note PyPI metadata discrepancy listing MIT) | GitHub `notAI-tech/NudeNet` commit `6ccc81c6c305cccfd46d92b414f8a5c0a816574d` (pinned locally via SHA-256 in `packaging/download-model.ps1`) |

## Test Dependencies (`tests/Unit/Aegis.UnitTests.csproj`)

| Package | Version | License | Provenance |
| --- | --- | --- | --- |
| `Microsoft.NET.Test.Sdk` | `17.11.1` | MIT | Microsoft / NuGet.org |
| `xunit` | `2.9.2` | Apache-2.0 | xUnit.net / NuGet.org |
| `xunit.runner.visualstudio` | `2.8.2` | Apache-2.0 | xUnit.net / NuGet.org |
