using Aegis.Desktop;
using Aegis.ProcessControl;
using Aegis.SharedContracts;
using Xunit;

namespace Aegis.UnitTests;

public sealed class DesktopCliTests
{
    private sealed class FakeEnumerator(IReadOnlyList<ProcessInstanceId> processes) : IProcessEnumerator
    {
        public IReadOnlyList<ProcessInstanceId> EnumerateAccessibleProcesses() => processes;
    }

    [Fact]
    public async Task Cli_AddTarget_AddWindow_Status_Run_Audit_WorkEndToEnd()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"aegis-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var cfgPath = Path.Combine(tempDir, "config.json");
        var auditPath = Path.Combine(tempDir, "audit.jsonl");
        var now = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero); // Monday 10:00 UTC

        var fakeProc = new ProcessInstanceId(1234, now.AddMinutes(-5), @"C:\APP\BROWSER.EXE");
        var sw = new StringWriter();
        var runner = new CliRunner(cfgPath, auditPath, new FakeEnumerator([fakeProc]), sw);

        try
        {
            Assert.Equal(0, await runner.RunAsync(["--help"], now));
            Assert.Equal(0, await runner.RunAsync(["--add-target", "--id", "t1", "--label", "Browser", "--path", @"C:\App\browser.exe"], now));
            Assert.Equal(0, await runner.RunAsync(["--add-window", "--id", "w1", "--start", "09:00", "--end", "17:00", "--days", "Mon"], now));
            Assert.Equal(0, await runner.RunAsync(["--status"], now));
            Assert.Equal(0, await runner.RunAsync(["--run"], now));
            Assert.Equal(0, await runner.RunAsync(["--audit", "--prune"], now));

            var output = sw.ToString();
            Assert.Contains("Targets configured: 1", output);
            Assert.Contains("Schedule active now", output);
            Assert.Contains("model_unavailable_fail_closed", output);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Cli_InvalidCommand_ReturnsExitCode2()
    {
        var sw = new StringWriter();
        var runner = new CliRunner(Path.GetTempFileName(), Path.GetTempFileName(), new FakeEnumerator([]), sw);
        var exit = await runner.RunAsync(["--does-not-exist"]);

        Assert.Equal(2, exit);
        Assert.Contains("Unknown command", sw.ToString());
    }
}
