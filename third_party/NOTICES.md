# Third-Party Notices

## Production Code (`src/*`)

| Project | Package | Version | License | Provenance |
| --- | --- | --- | --- | --- |
| `Aegis.Inference` | `Microsoft.ML.OnnxRuntime` | `1.19.2` | MIT | Microsoft / NuGet.org (CPU execution provider only) |

All other production modules (`SharedContracts`, `Policy`, `Storage`, `Capture`, `ProcessControl`, `SessionAgent`, `PolicyService`, `Desktop`, `DesktopGui`) have **zero** third-party NuGet dependencies and rely solely on the .NET 8 BCL.

## Optional Local Model (Downloaded at Setup Time — Not Committed)

| Model | Export | License | Provenance |
| --- | --- | --- | --- |
| `Falconsai/nsfw_image_detection` | `onnx-community/nsfw_image_detection-ONNX` (`onnx/model_uint8.onnx`) | Apache-2.0 | Hugging Face (pinned locally via SHA-256 in `packaging/download-model.ps1`) |

## Test Dependencies (`tests/Unit/Aegis.UnitTests.csproj`)

| Package | Version | License | Provenance |
| --- | --- | --- | --- |
| `Microsoft.NET.Test.Sdk` | `17.11.1` | MIT | Microsoft / NuGet.org |
| `xunit` | `2.9.2` | Apache-2.0 | xUnit.net / NuGet.org |
| `xunit.runner.visualstudio` | `2.8.2` | Apache-2.0 | xUnit.net / NuGet.org |
