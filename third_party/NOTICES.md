# Third-Party Notices

## Production Code (`src/*`)
- **Zero third-party NuGet dependencies.** All production modules rely solely on the .NET 8 Base Class Library (BCL), including `System.Text.Json` in `Aegis.Storage`.
- **No model weights bundled.** No third-party ML model artifacts are committed or downloaded.

## Test Dependencies (`tests/Unit/Aegis.UnitTests.csproj`)

| Package | Version | License | Provenance |
| --- | --- | --- | --- |
| `Microsoft.NET.Test.Sdk` | `17.11.1` | MIT | Microsoft / NuGet.org |
| `xunit` | `2.9.2` | Apache-2.0 | xUnit.net / NuGet.org |
| `xunit.runner.visualstudio` | `2.8.2` | Apache-2.0 | xUnit.net / NuGet.org |
