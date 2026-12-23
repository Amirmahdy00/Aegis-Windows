using Aegis.Capture;
using Aegis.Inference;
using Aegis.Policy;
using Aegis.ProcessControl;
using Aegis.SessionAgent;
using Aegis.SharedContracts;
using Aegis.Storage;
using Xunit;

namespace Aegis.UnitTests;

public sealed class MonitoringHostTests
{
    private sealed class FakeEnumerator(IReadOnlyList<ProcessInstanceId> processes) : IProcessEnumerator
    {
        public IReadOnlyList<ProcessInstanceId> EnumerateAccessibleProcesses() => processes;
    }

    private sealed class FakeAuditStore : IAuditStore
    {
        public List<AuditEvent> Events { get; } = new();
        public void Append(AuditEvent auditEvent) => Events.Add(auditEvent);
        public IReadOnlyList<AuditEvent> ReadAll() => Events;
        public int Prune(DateTimeOffset nowUtc) => 0;
    }

    private sealed class NoOpInspector : IProcessInspector
    {
        public ProcessInstanceId? InspectLiveInstance(int processId) => null;
        public bool RequestGracefulClose(int processId) => false;
        public bool TerminateSingleProcess(int processId) => false;
    }

    [Fact]
    public async Task MonitoringHost_RunsTick_StopsCleanly_AndPausesCaptureOutsideWindow()
    {
        var allDays = Enum.GetValues<DayOfWeek>().ToHashSet();
        var activeTime = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var inactiveTime = new DateTimeOffset(2026, 6, 1, 20, 0, 0, TimeSpan.Zero);
        var currentTime = activeTime;

        var schedule = new ScheduleEngine();
        schedule.SetWindows([new ScheduleWindow("w1", new TimeOnly(9, 0), new TimeOnly(17, 0), allDays, "UTC")]);

        var registry = new TargetRegistry();
        registry.Register(new TargetPolicy("p1", "App", @"C:\APP\TEST.EXE"));

        var capture = new WindowsGraphicsCaptureAdapterStub();
        var queue = new BoundedDropOldestQueue<CapturedFrame>(2);
        var classifier = new FailClosedUnverifiedClassifier();
        var decision = new DecisionEngine(new DecisionConfig(0.85, 3, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3)));
        var controller = new ProcessController(new NoOpInspector());
        var audit = new FakeAuditStore();
        var orchestrator = new SessionAgentOrchestrator(schedule, registry, capture, queue, classifier, decision, controller, audit);

        var fakeProc = new ProcessInstanceId(99, activeTime, @"C:\APP\TEST.EXE");
        await using var host = new MonitoringHost(orchestrator, new FakeEnumerator([fakeProc]), TimeSpan.FromMilliseconds(50), () => currentTime);

        var activeSnap = await host.RunTickOnceAsync();
        Assert.NotNull(activeSnap.LastDecision);
        Assert.Equal("model_unavailable_fail_closed", activeSnap.LastDecision!.ReasonCode);

        currentTime = inactiveTime;
        var inactiveSnap = await host.RunTickOnceAsync();
        Assert.Equal("schedule_inactive", inactiveSnap.LastDecision!.ReasonCode);
        Assert.True(capture.IsStopped);

        host.Start();
        await Task.Delay(80);
        await host.StopAsync();

        Assert.False(host.IsRunning);
        Assert.True(host.TickCount >= 2);
    }
}
