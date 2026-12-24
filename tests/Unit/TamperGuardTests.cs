using Aegis.Policy;
using Aegis.SharedContracts;
using Xunit;

namespace Aegis.UnitTests;

public sealed class TamperGuardTests
{
    private static readonly IReadOnlySet<DayOfWeek> AllDays = Enum.GetValues<DayOfWeek>().ToHashSet();

    private static ScheduleEngine CreateEngineWithWindow(TimeOnly start, TimeOnly end)
    {
        var engine = new ScheduleEngine();
        engine.SetWindows([new ScheduleWindow("work-lock", start, end, AllDays, "UTC", Enabled: true)]);
        return engine;
    }

    [Fact]
    public void ActiveWindow_LocksPauseExitRemoveLoosenAndUninstall()
    {
        var engine = CreateEngineWithWindow(new TimeOnly(8, 0), new TimeOnly(20, 0));
        var guard = new TamperGuard(engine);
        var activeNow = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

        Assert.False(guard.EvaluateAction(TamperSensitiveAction.PauseMonitoring, activeNow).Allowed);
        Assert.False(guard.EvaluateAction(TamperSensitiveAction.ExitApplication, activeNow).Allowed);
        Assert.False(guard.EvaluateAction(TamperSensitiveAction.RemoveTarget, activeNow).Allowed);
        Assert.False(guard.EvaluateAction(TamperSensitiveAction.LoosenSchedule, activeNow).Allowed);
        Assert.False(guard.EvaluateAction(TamperSensitiveAction.DisableProtection, activeNow).Allowed);
        Assert.False(guard.CheckUninstallAllowed(activeNow).Allowed);

        Assert.Equal("locked_active_window_pause", guard.EvaluateAction(TamperSensitiveAction.PauseMonitoring, activeNow).ReasonCode);
        Assert.Equal("locked_active_window_exit", guard.EvaluateAction(TamperSensitiveAction.ExitApplication, activeNow).ReasonCode);
        Assert.Equal("locked_active_window_uninstall", guard.CheckUninstallAllowed(activeNow).ReasonCode);
    }

    [Fact]
    public void OutsideActiveWindow_AllowsSensitiveActions()
    {
        var engine = CreateEngineWithWindow(new TimeOnly(8, 0), new TimeOnly(20, 0));
        var guard = new TamperGuard(engine);
        var outsideNow = new DateTimeOffset(2026, 12, 24, 22, 0, 0, TimeSpan.Zero);

        var result = guard.EvaluateAction(TamperSensitiveAction.PauseMonitoring, outsideNow);
        Assert.True(result.Allowed);
        Assert.Equal("allowed_outside_active_window", result.ReasonCode);
    }

    [Fact]
    public void Cooldown_QueuesChange_BlocksBeforeExpiry_AndAppliesOnlyOutsideActiveWindow()
    {
        var engine = CreateEngineWithWindow(new TimeOnly(8, 0), new TimeOnly(20, 0));
        var guard = new TamperGuard(engine, new TamperGuardConfig(CooldownPeriod: TimeSpan.FromHours(2)));
        var t0 = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

        var queued = guard.RequestDelayedChange(TamperSensitiveAction.RemoveTarget, t0, targetId: "chrome-1");
        Assert.False(queued.Allowed);
        Assert.NotNull(queued.PendingChange);
        Assert.Equal("change_queued_cooldown_required", queued.ReasonCode);

        var changeId = queued.PendingChange!.ChangeId;

        // Before cooldown expires
        var tooSoon = guard.TryApplyPendingChange(changeId, t0.AddHours(1));
        Assert.False(tooSoon.Allowed);
        Assert.Equal("cooldown_not_elapsed", tooSoon.ReasonCode);

        // Cooldown expired, still inside active window
        var stillActive = guard.TryApplyPendingChange(changeId, t0.AddHours(3));
        Assert.False(stillActive.Allowed);
        Assert.Equal("cooldown_elapsed_waiting_for_inactive_window", stillActive.ReasonCode);

        // Cooldown expired AND outside active window
        var ready = guard.TryApplyPendingChange(changeId, new DateTimeOffset(2026, 12, 24, 21, 0, 0, TimeSpan.Zero));
        Assert.True(ready.Allowed);
        Assert.Equal("pending_change_applied", ready.ReasonCode);
        Assert.Empty(guard.GetPendingChanges());
    }

    [Fact]
    public void CancelPendingChange_AlwaysRemovesQueuedRequest()
    {
        var engine = CreateEngineWithWindow(new TimeOnly(8, 0), new TimeOnly(20, 0));
        var guard = new TamperGuard(engine);
        var t0 = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

        var queued = guard.RequestDelayedChange(TamperSensitiveAction.LoosenSchedule, t0);
        Assert.Single(guard.GetPendingChanges());
        Assert.True(guard.CancelPendingChange(queued.PendingChange!.ChangeId));
        Assert.Empty(guard.GetPendingChanges());
    }

    [Fact]
    public void IsScheduleLoosening_DetectsRemovedOrNarrowedWindows()
    {
        var current = new List<ScheduleWindow>
        {
            new("w1", new TimeOnly(8, 0), new TimeOnly(20, 0), AllDays, "UTC", Enabled: true)
        };

        Assert.True(TamperGuard.IsScheduleLoosening(current, []));
        Assert.True(TamperGuard.IsScheduleLoosening(current, [current[0] with { Enabled = false }]));
        Assert.True(TamperGuard.IsScheduleLoosening(current, [current[0] with { EndLocal = new TimeOnly(18, 0) }]));
        Assert.False(TamperGuard.IsScheduleLoosening(current, [current[0] with { EndLocal = new TimeOnly(22, 0) }]));
    }

    [Fact]
    public void StateStore_RoundTrips_AndFailsClosedOnCorruptJson()
    {
        var path = Path.Combine(Path.GetTempPath(), $"aegis-tamper-{Guid.NewGuid():N}.json");
        try
        {
            var store = new TamperGuardStateStore(path);
            var t0 = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
            var pending = new PendingPolicyChange(Guid.NewGuid(), TamperSensitiveAction.PauseMonitoring, t0, t0.AddHours(24));

            store.Save(new TamperGuardState(1, [pending], t0));
            var (ok, loaded, reason) = store.Load();
            Assert.True(ok);
            Assert.Equal("state_loaded", reason);
            Assert.Single(loaded!.PendingChanges);
            Assert.Equal(pending.ChangeId, loaded.PendingChanges[0].ChangeId);

            File.WriteAllText(path, "{corrupt json");
            var (okBad, stateBad, reasonBad) = store.Load();
            Assert.False(okBad);
            Assert.Null(stateBad);
            Assert.Equal("state_corrupt_fail_closed", reasonBad);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
