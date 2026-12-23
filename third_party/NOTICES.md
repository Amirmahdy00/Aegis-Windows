# Third-Party Notices

## Production Code (`src/*`)

| Project | Package | Version | License | Provenance |
| --- | --- | --- | --- | --- |
| `Aegis.Inference` | `Microsoft.ML.OnnxRuntime` | `1.19.2` | MIT | Microsoft / NuGet.org (CPU execution provider only; no model weights bundled) |

All other production modules (`SharedContracts`, `Policy`, `Storage`, `Capture`, `ProcessControl`, `SessionAgent`, `PolicyService`, `Desktop`, `DesktopGui`) have **zero** third-party NuGet dependencies and rely solely on the .NET 8 BCL.

## Test Dependencies (`tests/Unit/Aegis.UnitTests.csproj`)

| Package | Version | License | Provenance |
| --- | --- | --- | --- |
| `Microsoft.NET.Test.Sdk` | `17.11.1` | MIT | Microsoft / NuGet.org |
| `xunit` | `2.9.2` | Apache-2.0 | xUnit.net / NuGet.org |
| `xunit.runner.visualstudio` | `2.8.2` | Apache-2.0 | xUnit.net / NuGet.org |
