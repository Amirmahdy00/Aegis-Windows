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
        Assert.False(guard.EvaluateAction(TamperSensitiveAction.ModifySettings, activeNow).Allowed);
        Assert.False(guard.CheckUninstallAllowed(activeNow).Allowed);

        Assert.Equal("locked_active_window_pause", guard.EvaluateAction(TamperSensitiveAction.PauseMonitoring, activeNow).ReasonCode);
        Assert.Equal("locked_active_window_exit", guard.EvaluateAction(TamperSensitiveAction.ExitApplication, activeNow).ReasonCode);
        Assert.Equal("locked_active_window_modify_settings", guard.EvaluateAction(TamperSensitiveAction.ModifySettings, activeNow).ReasonCode);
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
        // Splitting one window into two contiguous windows preserves combined coverage.
        Assert.False(TamperGuard.IsScheduleLoosening(current,
        [
            new("w1-a", new TimeOnly(8, 0), new TimeOnly(14, 0), AllDays, "UTC", Enabled: true),
            new("w1-b", new TimeOnly(14, 0), new TimeOnly(20, 0), AllDays, "UTC", Enabled: true)
        ]));
        // Leaving a gap between split windows loosens coverage.
        Assert.True(TamperGuard.IsScheduleLoosening(current,
        [
            new("w1-a", new TimeOnly(8, 0), new TimeOnly(13, 0), AllDays, "UTC", Enabled: true),
            new("w1-b", new TimeOnly(14, 0), new TimeOnly(20, 0), AllDays, "UTC", Enabled: true)
        ]));
        // Removing a redundant sub-window covered by a wider window is not loosening.
        var overlapping = new List<ScheduleWindow>
        {
            new("wide", new TimeOnly(8, 0), new TimeOnly(20, 0), AllDays, "UTC", Enabled: true),
            new("sub", new TimeOnly(10, 0), new TimeOnly(12, 0), AllDays, "UTC", Enabled: true)
        };
        Assert.False(TamperGuard.IsScheduleLoosening(overlapping, [overlapping[0]]));
        // Narrowing an unbounded window with a date bound loosens coverage.
        Assert.True(TamperGuard.IsScheduleLoosening(current, [current[0] with { StartDate = new DateOnly(2027, 1, 1) }]));
    }

    [Fact]
    public void StateStore_RoundTrips_AndFailsClosedOnCorruptJson()
    {
        var path = Path.Combine(Path.GetTempPath(), $"aegis-tamper-{Guid.NewGuid():N}.json");
        try
        {
            var store = new TamperGuardStateStore(path);
            var t0 = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
            var pending = new PendingPolicyChange(
                Guid.NewGuid(),
                TamperSensitiveAction.ModifySettings,
                t0,
                t0.AddHours(24),
                PayloadJson: "{\"positiveThreshold\":0.8}");

            store.Save(new TamperGuardState(1, [pending], t0));
            var (ok, loaded, reason) = store.Load();
            Assert.True(ok);
            Assert.Equal("state_loaded", reason);
            Assert.Single(loaded!.PendingChanges);
            Assert.Equal(pending.ChangeId, loaded.PendingChanges[0].ChangeId);
            Assert.Equal(pending.PayloadJson, loaded.PendingChanges[0].PayloadJson);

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
