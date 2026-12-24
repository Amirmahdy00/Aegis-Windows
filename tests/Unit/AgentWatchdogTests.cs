using Aegis.SessionAgent;
using Xunit;

namespace Aegis.UnitTests;

public sealed class AgentWatchdogTests
{
    private sealed class FakeProbe : IAgentHealthProbe
    {
        public AgentHeartbeat? Heartbeat { get; set; }
        public bool Alive { get; set; }

        public AgentHeartbeat? ReadLatestHeartbeat() => Heartbeat;
        public bool IsProcessAlive(int processId) => Alive;
    }

    private sealed class FakeLauncher : IAgentLauncher
    {
        public int StartCalls { get; private set; }
        public bool Succeed { get; set; } = true;

        public bool TryStartAgent()
        {
            StartCalls++;
            return Succeed;
        }
    }

    [Fact]
    public void HealthyAgent_DoesNotRestart()
    {
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        var probe = new FakeProbe
        {
            Heartbeat = new AgentHeartbeat(1234, now.AddSeconds(-2), ScheduleActive: true, ActiveWindowId: "w1"),
            Alive = true
        };
        var launcher = new FakeLauncher();
        var watchdog = new AgentWatchdog(new WatchdogConfig(TimeSpan.FromSeconds(15)), probe, launcher);

        var result = watchdog.EvaluateAndRecover(now);
        Assert.False(result.RestartAttempted);
        Assert.Equal("agent_healthy", result.ReasonCode);
        Assert.Equal(0, launcher.StartCalls);
    }

    [Fact]
    public void InactiveSchedule_DoesNotRestartStoppedAgent()
    {
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        var probe = new FakeProbe
        {
            Heartbeat = new AgentHeartbeat(1234, now.AddMinutes(-5), ScheduleActive: false),
            Alive = false
        };
        var launcher = new FakeLauncher();
        var watchdog = new AgentWatchdog(new WatchdogConfig(TimeSpan.FromSeconds(15)), probe, launcher);

        var result = watchdog.EvaluateAndRecover(now);
        Assert.False(result.RestartAttempted);
        Assert.Equal("schedule_inactive_no_restart", result.ReasonCode);
        Assert.Equal(0, launcher.StartCalls);
    }

    [Fact]
    public void ActiveWindowCrash_RestartsWithExponentialBackoff_AndStopsAtMaxCap()
    {
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        var probe = new FakeProbe
        {
            Heartbeat = new AgentHeartbeat(1234, now.AddSeconds(-30), ScheduleActive: true, ActiveWindowId: "w1"),
            Alive = false
        };
        var launcher = new FakeLauncher();
        var config = new WatchdogConfig(
            HeartbeatTimeout: TimeSpan.FromSeconds(15),
            MaxRestartsPerWindow: 2,
            RestartWindow: TimeSpan.FromMinutes(10),
            BaseBackoff: TimeSpan.FromSeconds(5),
            MaxBackoff: TimeSpan.FromSeconds(60));
        var watchdog = new AgentWatchdog(config, probe, launcher);

        // Attempt 1 succeeds, sets 5s backoff
        var r1 = watchdog.EvaluateAndRecover(now);
        Assert.True(r1.RestartAttempted);
        Assert.True(r1.RestartSucceeded);
        Assert.Equal(TimeSpan.FromSeconds(5), r1.NextBackoff);
        Assert.Equal(1, launcher.StartCalls);

        // Within backoff window -> blocked
        var rBackoff = watchdog.EvaluateAndRecover(now.AddSeconds(2));
        Assert.False(rBackoff.RestartAttempted);
        Assert.Equal("watchdog_backoff_active", rBackoff.ReasonCode);
        Assert.Equal(1, launcher.StartCalls);

        // Attempt 2 succeeds, sets 10s backoff
        var r2 = watchdog.EvaluateAndRecover(now.AddSeconds(6));
        Assert.True(r2.RestartAttempted);
        Assert.Equal(TimeSpan.FromSeconds(10), r2.NextBackoff);
        Assert.Equal(2, launcher.StartCalls);

        // Attempt 3 hits cap -> fail closed
        var rCap = watchdog.EvaluateAndRecover(now.AddSeconds(30));
        Assert.False(rCap.RestartAttempted);
        Assert.Equal("watchdog_max_restarts_exhausted_fail_closed", rCap.ReasonCode);
        Assert.Equal(2, launcher.StartCalls);
    }

    [Fact]
    public void HeartbeatFileStore_RoundTripsMetadataOnly()
    {
        var path = Path.Combine(Path.GetTempPath(), $"aegis-hb-{Guid.NewGuid():N}.json");
        try
        {
            var store = new HeartbeatFileStore(path);
            var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
            store.Write(new AgentHeartbeat(4242, now, ScheduleActive: true, ActiveWindowId: "focus-1", Version: "lite"));

            var read = store.Read();
            Assert.NotNull(read);
            Assert.Equal(4242, read!.ProcessId);
            Assert.True(read.ScheduleActive);
            Assert.Equal("focus-1", read.ActiveWindowId);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
