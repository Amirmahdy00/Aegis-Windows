using Aegis.Capture;
using Aegis.Inference;
using Aegis.Policy;
using Aegis.ProcessControl;
using Aegis.SessionAgent;
using Aegis.SharedContracts;
using Aegis.Storage;
using Xunit;

namespace Aegis.UnitTests;

public sealed class FailClosedTests
{
    private sealed class FakeProcessInspector(ProcessInstanceId? live) : IProcessInspector
    {
        public int GracefulCloseCalls { get; private set; }
        public int TerminateCalls { get; private set; }

        public ProcessInstanceId? InspectLiveInstance(int processId) => live;
        public bool RequestGracefulClose(int processId) { GracefulCloseCalls++; return true; }
        public bool TerminateSingleProcess(int processId) { TerminateCalls++; return true; }
    }

    private sealed class FakeAuditStore : IAuditStore
    {
        public List<AuditEvent> Events { get; } = new();
        public void Append(AuditEvent auditEvent) => Events.Add(auditEvent);
        public IReadOnlyList<AuditEvent> ReadAll() => Events;
        public int Prune(DateTimeOffset nowUtc) => 0;
    }

    [Fact]
    public async Task MissingModelClassifier_FailsClosedAndDisposesFrame()
    {
        var now = DateTimeOffset.UtcNow;
        var instance = new ProcessInstanceId(10, now, @"C:\App\browser.exe");
        var frame = new CapturedFrame(
            new FrameMetadata(Guid.NewGuid(), 1, instance, now, 64, 64, CaptureSurfaceState.Inspectable),
            new byte[] { 1, 2, 3, 4 });

        var classifier = new FailClosedUnverifiedClassifier();
        var score = await classifier.ClassifyAsync(frame, now, CancellationToken.None);

        Assert.False(classifier.IsModelReady);
        Assert.Equal(ClassifierStatus.ModelUnavailable, score.Status);
        Assert.True(frame.IsDisposed);
    }

    [Fact]
    public void WgcStub_HasNoDesktopFallback_AndReportsNotInspectable()
    {
        var stub = new WindowsGraphicsCaptureAdapterStub();
        Assert.False(stub.AllowWholeDesktopFallback);

        var result = stub.CaptureTargetWindowAsync(
            new ProcessInstanceId(1, DateTimeOffset.UtcNow, @"C:\App\browser.exe"),
            CancellationToken.None).GetAwaiter().GetResult();

        Assert.Equal(CaptureSurfaceState.NotInspectableUnavailable, result.SurfaceState);
        Assert.Null(result.Frame);
    }

    [Fact]
    public void ProcessController_RejectsMismatchedIdentity_BeforeAnyAction()
    {
        var t0 = DateTimeOffset.UtcNow;
        var expected = new ProcessInstanceId(500, t0, @"C:\App\browser.exe", "SIGN-1");
        var reused = new ProcessInstanceId(500, t0.AddSeconds(10), @"C:\App\browser.exe", "SIGN-1");
        var inspector = new FakeProcessInspector(reused);
        var controller = new ProcessController(inspector);

        var result = controller.Execute(expected, EnforcementAction.RequestGracefulClose, requireSignerMatch: true, allowSingleProcessTermination: false);

        Assert.False(result.Executed);
        Assert.Equal("identity_revalidation_failed", result.ReasonCode);
        Assert.Equal(0, inspector.GracefulCloseCalls);
        Assert.Equal(0, inspector.TerminateCalls);
    }

    [Fact]
    public async Task SessionAgent_StopsCaptureOutsideWindow_AndFailsClosedWhenModelMissing()
    {
        var now = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var allDays = Enum.GetValues<DayOfWeek>().ToHashSet();
        var schedule = new ScheduleEngine();
        schedule.SetWindows([new ScheduleWindow("w1", new TimeOnly(9, 0), new TimeOnly(17, 0), allDays, "UTC")]);

        var registry = new TargetRegistry();
        registry.Register(new TargetPolicy("p1", "Browser", @"C:\App\browser.exe"));

        var capture = new WindowsGraphicsCaptureAdapterStub();
        var queue = new BoundedDropOldestQueue<CapturedFrame>(2);
        var classifier = new FailClosedUnverifiedClassifier();
        var decisionEngine = new DecisionEngine(new DecisionConfig(0.85, 3, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3)));
        var controller = new ProcessController(new FakeProcessInspector(null));
        var audit = new FakeAuditStore();

        var agent = new SessionAgentOrchestrator(schedule, registry, capture, queue, classifier, decisionEngine, controller, audit);
        var candidate = new ProcessInstanceId(42, now, @"C:\App\browser.exe");

        // Inside window but no verified model -> DegradedFailClosed
        var activeDecision = await agent.TickAsync(candidate, now);
        Assert.Equal(EnforcementAction.None, activeDecision.Action);
        Assert.True(activeDecision.FailClosed);
        Assert.Equal(ComponentHealth.DegradedFailClosed, agent.CurrentHealth.Overall);
        Assert.True(capture.IsStopped);

        // Outside window -> stops capture immediately
        var inactiveDecision = await agent.TickAsync(candidate, now.AddHours(10));
        Assert.Equal("schedule_inactive", inactiveDecision.ReasonCode);
        Assert.True(capture.IsStopped);
    }
}
