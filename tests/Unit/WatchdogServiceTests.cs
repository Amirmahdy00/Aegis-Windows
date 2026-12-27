using Aegis.SessionAgent;
using Aegis.WatchdogService;
using Xunit;

namespace Aegis.UnitTests;

public sealed class WatchdogServiceTests
{
    private sealed class StubProbe(AgentHeartbeat? heartbeat, bool isAlive) : IAgentHealthProbe
    {
        public AgentHeartbeat? Heartbeat { get; set; } = heartbeat;
        public bool IsAlive { get; set; } = isAlive;

        public AgentHeartbeat? ReadLatestHeartbeat() => Heartbeat;
        public bool IsProcessAlive(int processId) => IsAlive;
    }

    private sealed class StubLauncher(bool succeed = true) : IAgentLauncher
    {
        public int StartCount { get; private set; }
        public bool Succeed { get; set; } = succeed;

        public bool TryStartAgent()
        {
            StartCount++;
            return Succeed;
        }
    }

    private static WatchdogServiceOptions CreateOptions(
        int timeoutSeconds = 15,
        int maxRestarts = 5,
        int baseBackoffSeconds = 5,
        int maxBackoffSeconds = 60) => new(
        ConsoleMode: true,
        AgentExecutablePath: @"C:\Program Files\AegisWindows\Aegis.DesktopGui.exe",
        HeartbeatPath: @"C:\ProgramData\AegisWindows\heartbeat.json",
        PollInterval: TimeSpan.FromMilliseconds(20),
        HeartbeatTimeout: TimeSpan.FromSeconds(timeoutSeconds),
        MaxRestartsPerWindow: maxRestarts,
        RestartWindow: TimeSpan.FromMinutes(10),
        BaseBackoff: TimeSpan.FromSeconds(baseBackoffSeconds),
        MaxBackoff: TimeSpan.FromSeconds(maxBackoffSeconds));

    [Fact]
    public void OptionsParse_ReadsExplicitArguments()
    {
        var opts = WatchdogServiceOptions.Parse([
            "--console",
            "--agent-exe", @"C:\Apps\Aegis.DesktopGui.exe",
            "--heartbeat", @"C:\Data\heartbeat.json",
            "--poll-seconds", "3",
            "--timeout-seconds", "20",
            "--max-restarts", "4",
            "--restart-window-minutes", "15",
            "--base-backoff-seconds", "2",
            "--max-backoff-seconds", "30"
        ]);

        Assert.True(opts.ConsoleMode);
        Assert.Equal(@"C:\Apps\Aegis.DesktopGui.exe", opts.AgentExecutablePath);
        Assert.Equal(@"C:\Data\heartbeat.json", opts.HeartbeatPath);
        Assert.Equal(TimeSpan.FromSeconds(3), opts.PollInterval);
        Assert.Equal(TimeSpan.FromSeconds(20), opts.HeartbeatTimeout);
        Assert.Equal(4, opts.MaxRestartsPerWindow);
        Assert.Equal(TimeSpan.FromMinutes(15), opts.RestartWindow);
        Assert.Equal(TimeSpan.FromSeconds(2), opts.BaseBackoff);
        Assert.Equal(TimeSpan.FromSeconds(30), opts.MaxBackoff);
    }

    [Fact]
    public void WatchdogHost_DoesNotRestart_WhenScheduleInactive()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var probe = new StubProbe(new AgentHeartbeat(100, now.AddMinutes(-5), ScheduleActive: false), isAlive: false);
        var launcher = new StubLauncher();
        var host = new WatchdogServiceHost(CreateOptions(), probe, launcher);

        var result = host.RunOnce(now);

        Assert.False(result.RestartAttempted);
        Assert.Equal(0, launcher.StartCount);
        Assert.Equal("schedule_inactive_no_restart", result.ReasonCode);
    }

    [Fact]
    public void WatchdogHost_DoesNotRestart_WhenHeartbeatFreshAndProcessAlive()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var probe = new StubProbe(new AgentHeartbeat(100, now.AddSeconds(-5), ScheduleActive: true), isAlive: true);
        var launcher = new StubLauncher();
        var host = new WatchdogServiceHost(CreateOptions(timeoutSeconds: 15), probe, launcher);

        var result = host.RunOnce(now);

        Assert.False(result.RestartAttempted);
        Assert.Equal(0, launcher.StartCount);
        Assert.Equal("agent_healthy", result.ReasonCode);
    }

    [Fact]
    public void WatchdogHost_Restarts_WhenScheduleActiveAndHeartbeatStale()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var probe = new StubProbe(new AgentHeartbeat(100, now.AddSeconds(-30), ScheduleActive: true), isAlive: true);
        var launcher = new StubLauncher(succeed: true);
        var host = new WatchdogServiceHost(CreateOptions(timeoutSeconds: 15), probe, launcher);

        var result = host.RunOnce(now);

        Assert.True(result.RestartAttempted);
        Assert.True(result.RestartSucceeded);
        Assert.Equal(1, launcher.StartCount);
        Assert.Equal(1, result.RestartsInWindow);
    }

    [Fact]
    public void WatchdogHost_EnforcesBackoffAndMaxRestartLimit()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var probe = new StubProbe(new AgentHeartbeat(100, now.AddMinutes(-1), ScheduleActive: true), isAlive: false);
        var launcher = new StubLauncher(succeed: true);
        var host = new WatchdogServiceHost(
            CreateOptions(timeoutSeconds: 15, maxRestarts: 2, baseBackoffSeconds: 5, maxBackoffSeconds: 60),
            probe,
            launcher);

        var first = host.RunOnce(now);
        Assert.True(first.RestartAttempted);
        Assert.Equal(TimeSpan.FromSeconds(5), first.NextBackoff);

        // Inside 5s backoff window -> gated
        var gated = host.RunOnce(now.AddSeconds(2));
        Assert.False(gated.RestartAttempted);
        Assert.Equal("watchdog_backoff_active", gated.ReasonCode);

        // After 5s backoff -> second restart allowed
        var second = host.RunOnce(now.AddSeconds(6));
        Assert.True(second.RestartAttempted);
        Assert.Equal(2, second.RestartsInWindow);

        // Max restarts (2 per 10m) reached
        var capped = host.RunOnce(now.AddSeconds(30));
        Assert.False(capped.RestartAttempted);
        Assert.Equal("watchdog_max_restarts_exhausted_fail_closed", capped.ReasonCode);
        Assert.Equal(2, launcher.StartCount);
    }

    [Fact]
    public async Task WatchdogHost_RunLoopAsync_CancelsCleanly()
    {
        var now = DateTimeOffset.UtcNow;
        var probe = new StubProbe(new AgentHeartbeat(100, now, ScheduleActive: false), isAlive: true);
        var launcher = new StubLauncher();
        var host = new WatchdogServiceHost(CreateOptions(), probe, launcher);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(60));
        await host.RunLoopAsync(cts.Token);

        Assert.Equal(0, launcher.StartCount);
    }
}
