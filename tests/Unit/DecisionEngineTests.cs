using Aegis.Policy;
using Aegis.SharedContracts;
using Xunit;

namespace Aegis.UnitTests;

public sealed class DecisionEngineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly ProcessInstanceId ProcA = new(100, T0, @"C:\App\browser.exe", "SIGN-1");
    private static readonly ProcessInstanceId ProcB = new(200, T0.AddSeconds(1), @"C:\App\browser.exe", "SIGN-1");

    private static DecisionEngine CreateEngine(bool allowTerminate = false) =>
        new(new DecisionConfig(
            PositiveThreshold: 0.85,
            ConfirmationCount: 3,
            MaxFrameAge: TimeSpan.FromSeconds(5),
            GracePeriod: TimeSpan.FromSeconds(3),
            AllowSingleProcessTermination: allowTerminate));

    [Fact]
    public void SinglePositive_DoesNotTriggerEnforcement()
    {
        var engine = CreateEngine();
        var score = new InferenceScore(Guid.NewGuid(), ProcA, T0, T0, 0.95, ClassifierStatus.Ok);

        var decision = engine.Evaluate(score, scheduleActive: true, nowUtc: T0);
        Assert.Equal(EnforcementAction.None, decision.Action);
        Assert.Equal("awaiting_confirmation", decision.ReasonCode);
    }

    [Fact]
    public void StaleFrame_IsRejectedFailClosed()
    {
        var engine = CreateEngine();
        var score = new InferenceScore(Guid.NewGuid(), ProcA, T0.AddSeconds(-10), T0, 0.99, ClassifierStatus.Ok);

        var decision = engine.Evaluate(score, scheduleActive: true, nowUtc: T0);
        Assert.Equal(EnforcementAction.None, decision.Action);
        Assert.True(decision.FailClosed);
        Assert.Equal("stale_frame_rejected", decision.ReasonCode);
    }

    [Fact]
    public void InstanceChange_ResetsConfirmationEvidence()
    {
        var engine = CreateEngine();
        engine.Evaluate(new InferenceScore(Guid.NewGuid(), ProcA, T0, T0, 0.95, ClassifierStatus.Ok), true, T0);
        engine.Evaluate(new InferenceScore(Guid.NewGuid(), ProcA, T0.AddSeconds(1), T0.AddSeconds(1), 0.95, ClassifierStatus.Ok), true, T0.AddSeconds(1));
        Assert.Equal(2, engine.ConsecutivePositives);

        var decision = engine.Evaluate(new InferenceScore(Guid.NewGuid(), ProcB, T0.AddSeconds(2), T0.AddSeconds(2), 0.95, ClassifierStatus.Ok), true, T0.AddSeconds(2));
        Assert.Equal(EnforcementAction.None, decision.Action);
        Assert.Equal(1, engine.ConsecutivePositives);
        Assert.Equal(ProcB, engine.BoundInstance);
    }

    [Fact]
    public void InactiveSchedule_BlocksAndResets()
    {
        var engine = CreateEngine();
        engine.Evaluate(new InferenceScore(Guid.NewGuid(), ProcA, T0, T0, 0.95, ClassifierStatus.Ok), true, T0);
        var decision = engine.Evaluate(new InferenceScore(Guid.NewGuid(), ProcA, T0.AddSeconds(1), T0.AddSeconds(1), 0.95, ClassifierStatus.Ok), false, T0.AddSeconds(1));

        Assert.Equal(EnforcementAction.None, decision.Action);
        Assert.True(decision.FailClosed);
        Assert.Equal(0, engine.ConsecutivePositives);
    }

    [Fact]
    public void DistinctFrames_AndGracePeriod_TriggerGracefulClose()
    {
        var engine = CreateEngine(allowTerminate: false);

        var d1 = engine.Evaluate(new InferenceScore(Guid.NewGuid(), ProcA, T0, T0, 0.90, ClassifierStatus.Ok), true, T0);
        var d2 = engine.Evaluate(new InferenceScore(Guid.NewGuid(), ProcA, T0.AddSeconds(1), T0.AddSeconds(1), 0.92, ClassifierStatus.Ok), true, T0.AddSeconds(1));
        var d3 = engine.Evaluate(new InferenceScore(Guid.NewGuid(), ProcA, T0.AddSeconds(2), T0.AddSeconds(2), 0.93, ClassifierStatus.Ok), true, T0.AddSeconds(2));
        var d4 = engine.Evaluate(new InferenceScore(Guid.NewGuid(), ProcA, T0.AddSeconds(4), T0.AddSeconds(4), 0.95, ClassifierStatus.Ok), true, T0.AddSeconds(4));
        var d5 = engine.Evaluate(new InferenceScore(Guid.NewGuid(), ProcA, T0.AddSeconds(5), T0.AddSeconds(5), 0.96, ClassifierStatus.Ok), true, T0.AddSeconds(5));

        Assert.Equal("awaiting_confirmation", d1.ReasonCode);
        Assert.Equal("awaiting_confirmation", d2.ReasonCode);
        Assert.Equal("grace_period_started", d3.ReasonCode);
        Assert.Equal("grace_period_active", d4.ReasonCode);
        Assert.Equal(EnforcementAction.RequestGracefulClose, d5.Action);
    }
}
