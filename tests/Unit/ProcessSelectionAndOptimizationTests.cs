using Aegis.Capture;
using Aegis.Inference;
using Aegis.Policy;
using Aegis.ProcessControl;
using Aegis.SessionAgent;
using Aegis.SharedContracts;
using Aegis.Storage;
using Xunit;

namespace Aegis.UnitTests;

public sealed class ProcessSelectionAndOptimizationTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 24, 8, 42, 0, TimeSpan.Zero);
    private static readonly IReadOnlySet<DayOfWeek> AllDays = Enum.GetValues<DayOfWeek>().ToHashSet();

    private sealed class FakeWindowDiscovery(Dictionary<int, IReadOnlyList<DiscoveredWindow>> map) : IWindowDiscovery
    {
        public IReadOnlyList<DiscoveredWindow> EnumerateWindowsForProcess(int processId) =>
            map.TryGetValue(processId, out var windows) ? windows : Array.Empty<DiscoveredWindow>();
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

    private sealed class FakeCaptureAdapter(Func<ProcessInstanceId, CaptureResult> handler) : IWindowCaptureAdapter
    {
        public bool AllowWholeDesktopFallback => false;
        public Task<CaptureResult> CaptureTargetWindowAsync(ProcessInstanceId targetInstance, CancellationToken cancellationToken) =>
            Task.FromResult(handler(targetInstance));
        public void Stop() { }
    }

    private sealed class CountingClassifier(double score) : IContentClassifier
    {
        public bool IsModelReady => true;
        public int CallCount { get; private set; }
        public CropRect? LastRoi { get; private set; }

        public Task<InferenceScore> ClassifyAsync(CapturedFrame frame, DateTimeOffset nowUtc, CancellationToken cancellationToken)
        {
            CallCount++;
            LastRoi = frame.RegionOfInterest;
            frame.Dispose();
            return Task.FromResult(new InferenceScore(
                frame.Metadata.FrameId,
                frame.Metadata.InstanceId,
                frame.Metadata.CapturedAtUtc,
                nowUtc,
                score,
                ClassifierStatus.Ok));
        }
    }

    private static byte[] CreatePatternBgra(int width, int height, byte baseVal)
    {
        var buffer = new byte[width * height * 4];
        for (var i = 0; i < buffer.Length; i += 4)
        {
            var v = (byte)Math.Clamp(baseVal + ((i / 4) % 17), 0, 255);
            buffer[i] = v;
            buffer[i + 1] = v;
            buffer[i + 2] = v;
            buffer[i + 3] = 255;
        }
        return buffer;
    }

    private static byte[] CreateCenterRegionFrameBgra(int width, int height, byte bgVal, byte centerVal)
    {
        var buffer = new byte[width * height * 4];
        var xStart = width / 3;
        var xEnd = (width * 2) / 3;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var v = (x >= xStart && x < xEnd) ? centerVal : bgVal;
                var idx = (y * width + x) * 4;
                buffer[idx] = v;
                buffer[idx + 1] = v;
                buffer[idx + 2] = v;
                buffer[idx + 3] = 255;
            }
        }
        return buffer;
    }

    [Fact]
    public void NotInspectableNoWindow_NeverIncrementsConfirmation_AndKeepsFailClosed()
    {
        var schedule = new ScheduleEngine();
        schedule.SetWindows([new ScheduleWindow("w1", new TimeOnly(0, 0), new TimeOnly(23, 59), AllDays, "UTC")]);

        var registry = new TargetRegistry();
        registry.Register(new TargetPolicy("chrome", "Chrome", @"C:\CHROME.EXE"));

        var windowMap = new Dictionary<int, IReadOnlyList<DiscoveredWindow>>
        {
            [9748] = Array.Empty<DiscoveredWindow>()
        };

        var capture = new FakeCaptureAdapter(_ => throw new InvalidOperationException("Should not capture windowless PID."));
        var classifier = new CountingClassifier(0.99);
        var decisionEngine = new DecisionEngine(new DecisionConfig(0.85, 3, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3)));
        var orchestrator = new SessionAgentOrchestrator(
            schedule,
            registry,
            capture,
            new BoundedDropOldestQueue<CapturedFrame>(2),
            classifier,
            decisionEngine,
            new ProcessController(new NoOpInspector()),
            new FakeAuditStore(),
            new FakeWindowDiscovery(windowMap));

        var helperPid = new ProcessInstanceId(9748, T0, @"C:\CHROME.EXE");
        for (var i = 0; i < 5; i++)
        {
            var d = orchestrator.TickAsync(helperPid, T0.AddSeconds(i)).GetAwaiter().GetResult();
            Assert.Equal(EnforcementAction.None, d.Action);
            Assert.True(d.FailClosed);
            Assert.Equal("not_inspectable_no_window", d.ReasonCode);
            Assert.Equal(ComponentHealth.DegradedFailClosed, orchestrator.CurrentHealth.Overall);
            Assert.Equal(0, orchestrator.LastTelemetry!.ConsecutivePositives);
            Assert.Null(orchestrator.LastTelemetry.LastScore);
        }

        Assert.Equal(0, classifier.CallCount);
        Assert.Equal(0, decisionEngine.GetConsecutivePositives("chrome", helperPid));
    }

    [Fact]
    public void ConfirmationCounter_IsIsolatedPerPolicyPidAndCreationTime()
    {
        var engine = new DecisionEngine(new DecisionConfig(0.85, 3, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(3)));
        var pidA = new ProcessInstanceId(9748, T0, @"C:\CHROME.EXE");
        var pidB = new ProcessInstanceId(2908, T0.AddSeconds(1), @"C:\CHROME.EXE");
        var pidAReused = new ProcessInstanceId(9748, T0.AddMinutes(5), @"C:\CHROME.EXE");

        // Build 2 confirmations on pidA under policy "chrome".
        engine.Evaluate(new InferenceScore(Guid.NewGuid(), pidA, T0, T0, 0.95, ClassifierStatus.Ok), true, T0, policyId: "chrome");
        engine.Evaluate(new InferenceScore(Guid.NewGuid(), pidA, T0.AddSeconds(1), T0.AddSeconds(1), 0.95, ClassifierStatus.Ok), true, T0.AddSeconds(1), policyId: "chrome");
        Assert.Equal(2, engine.GetConsecutivePositives("chrome", pidA));

        // pidB must start cleanly at 1 — never carrying over pidA's confirmations.
        var decisionB = engine.Evaluate(new InferenceScore(Guid.NewGuid(), pidB, T0.AddSeconds(2), T0.AddSeconds(2), 0.95, ClassifierStatus.Ok), true, T0.AddSeconds(2), policyId: "chrome");
        Assert.Equal(EnforcementAction.None, decisionB.Action);
        Assert.Equal("awaiting_confirmation", decisionB.ReasonCode);
        Assert.Equal(1, engine.GetConsecutivePositives("chrome", pidB));

        // Same PID with a different CreationTimeUtc must also start fresh.
        Assert.Equal(0, engine.GetConsecutivePositives("chrome", pidAReused));
        // Different PolicyId must also be isolated.
        Assert.Equal(0, engine.GetConsecutivePositives("other-policy", pidA));
    }

    [Fact]
    public void SelectCandidatesForTick_PrefersLargestWindowedPid_AndSkipsHelpers()
    {
        var schedule = new ScheduleEngine();
        var registry = new TargetRegistry();
        registry.Register(new TargetPolicy("chrome", "Chrome", @"C:\CHROME.EXE"));

        var windowMap = new Dictionary<int, IReadOnlyList<DiscoveredWindow>>
        {
            [9748] = Array.Empty<DiscoveredWindow>(),
            [10524] = [new DiscoveredWindow(new IntPtr(1), 10524, IsVisible: true, IsMinimized: false, Width: 50, Height: 50)],
            [2908] = [new DiscoveredWindow(new IntPtr(2), 2908, IsVisible: true, IsMinimized: false, Width: 1280, Height: 720)],
            [4100] = [new DiscoveredWindow(new IntPtr(3), 4100, IsVisible: true, IsMinimized: false, Width: 800, Height: 600)]
        };

        var orchestrator = new SessionAgentOrchestrator(
            schedule,
            registry,
            new WindowsGraphicsCaptureAdapterStub(),
            new BoundedDropOldestQueue<CapturedFrame>(2),
            new FailClosedUnverifiedClassifier(),
            new DecisionEngine(new DecisionConfig(0.85, 3, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3))),
            new ProcessController(new NoOpInspector()),
            new FakeAuditStore(),
            new FakeWindowDiscovery(windowMap));

        var candidates = new[]
        {
            new ProcessInstanceId(9748, T0, @"C:\CHROME.EXE"),
            new ProcessInstanceId(10524, T0, @"C:\CHROME.EXE"),
            new ProcessInstanceId(4100, T0, @"C:\CHROME.EXE"),
            new ProcessInstanceId(2908, T0, @"C:\CHROME.EXE")
        };

        var selected = orchestrator.SelectCandidatesForTick(candidates);
        Assert.Equal([2908, 4100], selected.Select(c => c.ProcessId).ToArray());
    }

    [Fact]
    public void UnchangedFrameSignature_DetectsUnchangedAndChangedFrames()
    {
        var baseFrame = CreatePatternBgra(64, 64, 100);
        var minorNoiseFrame = CreatePatternBgra(64, 64, 101);
        var changedFrame = CreatePatternBgra(64, 64, 140);

        var sigBase = Win32WindowCaptureAdapter.ComputeGrayscaleSignature(baseFrame, 64, 64);
        var sigMinor = Win32WindowCaptureAdapter.ComputeGrayscaleSignature(minorNoiseFrame, 64, 64);
        var sigChanged = Win32WindowCaptureAdapter.ComputeGrayscaleSignature(changedFrame, 64, 64);

        Assert.Equal(Win32WindowCaptureAdapter.SignatureLength, sigBase.Length);
        Assert.True(Win32WindowCaptureAdapter.IsFrameUnchanged(sigBase, sigBase));
        Assert.True(Win32WindowCaptureAdapter.IsFrameUnchanged(sigBase, sigMinor));
        Assert.False(Win32WindowCaptureAdapter.IsFrameUnchanged(sigBase, sigChanged));
    }

    [Fact]
    public void MotionRoi_IsolatesChangingCenterVideo_AndFallsBackOnStaticOrLargeChange()
    {
        const int w = 640;
        const int h = 360;

        var frameA = CreateCenterRegionFrameBgra(w, h, bgVal: 30, centerVal: 80);
        var frameB = CreateCenterRegionFrameBgra(w, h, bgVal: 30, centerVal: 200);
        var frameFullChange = CreateCenterRegionFrameBgra(w, h, bgVal: 180, centerVal: 200);

        var gridA = Win32WindowCaptureAdapter.ComputeMotionGrid(frameA, w, h);
        var gridB = Win32WindowCaptureAdapter.ComputeMotionGrid(frameB, w, h);
        var gridFullChange = Win32WindowCaptureAdapter.ComputeMotionGrid(frameFullChange, w, h);

        Assert.Equal(Win32WindowCaptureAdapter.MotionGridLength, gridA.Length);

        // Changing center vertical video (~33% width) produces a Motion ROI well inside 5%..75%.
        var hasMotion = Win32WindowCaptureAdapter.TryComputeMotionRoi(gridA, gridB, w, h, out var roi);
        Assert.True(hasMotion);
        Assert.InRange(roi.X, w / 4, w / 3);
        Assert.True(roi.Width < w * 0.6);
        Assert.True(roi.Height >= 64);

        // Static frame falls back.
        Assert.False(Win32WindowCaptureAdapter.TryComputeMotionRoi(gridA, gridA, w, h, out _));

        // >75% change (e.g. tab switch / full scroll) falls back.
        Assert.False(Win32WindowCaptureAdapter.TryComputeMotionRoi(gridA, gridFullChange, w, h, out _));
    }

    [Fact]
    public async Task Orchestrator_UsesMotionRoi_AndReportsTelemetry_WhilePreservingUnchangedSkip()
    {
        var schedule = new ScheduleEngine();
        schedule.SetWindows([new ScheduleWindow("w1", new TimeOnly(0, 0), new TimeOnly(23, 59), AllDays, "UTC")]);

        var registry = new TargetRegistry();
        registry.Register(new TargetPolicy("chrome", "Chrome", @"C:\CHROME.EXE"));

        var proc = new ProcessInstanceId(2908, T0, @"C:\CHROME.EXE");
        var tick = 0;
        var capture = new FakeCaptureAdapter(p =>
        {
            var centerVal = tick == 0 ? (byte)80 : (byte)200;
            var pixels = CreateCenterRegionFrameBgra(320, 180, bgVal: 25, centerVal: centerVal);
            var meta = new FrameMetadata(Guid.NewGuid(), tick + 1, p, T0.AddSeconds(tick), 320, 180, CaptureSurfaceState.Inspectable);
            return new CaptureResult(CaptureSurfaceState.Inspectable, new CapturedFrame(meta, pixels), "captured_test");
        });

        var classifier = new CountingClassifier(0.25);
        using var orchestrator = new SessionAgentOrchestrator(
            schedule,
            registry,
            capture,
            new BoundedDropOldestQueue<CapturedFrame>(2),
            classifier,
            new DecisionEngine(new DecisionConfig(0.55, 3, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(3))),
            new ProcessController(new NoOpInspector()),
            new FakeAuditStore());

        // Tick 0: initial frame (no prior grid) -> Uniform Border Auto-Crop.
        await orchestrator.TickAsync(proc, T0);
        Assert.Equal(1, classifier.CallCount);
        Assert.Contains("roi=crop", orchestrator.LastTelemetry!.CaptureStatus);

        // Tick 1: only center region changed -> Motion ROI.
        tick = 1;
        await orchestrator.TickAsync(proc, T0.AddSeconds(1));
        Assert.Equal(2, classifier.CallCount);
        Assert.Contains("roi=motion", orchestrator.LastTelemetry!.CaptureStatus);
        Assert.NotNull(classifier.LastRoi);

        // Tick 2: identical frame -> skipped via reused_unchanged_frame.
        await orchestrator.TickAsync(proc, T0.AddSeconds(2));
        Assert.Equal(2, classifier.CallCount);
        Assert.Contains("reused_unchanged_frame", orchestrator.LastTelemetry!.CaptureStatus);
    }

    [Fact]
    public async Task Orchestrator_ReusesScoreForUnchangedFrame_AndSkipsSecondInference()
    {
        var schedule = new ScheduleEngine();
        schedule.SetWindows([new ScheduleWindow("w1", new TimeOnly(0, 0), new TimeOnly(23, 59), AllDays, "UTC")]);

        var registry = new TargetRegistry();
        registry.Register(new TargetPolicy("chrome", "Chrome", @"C:\CHROME.EXE"));

        var proc = new ProcessInstanceId(2908, T0, @"C:\CHROME.EXE");
        var capture = new FakeCaptureAdapter(p =>
        {
            var pixels = CreatePatternBgra(64, 64, 90);
            var meta = new FrameMetadata(Guid.NewGuid(), 1, p, T0, 64, 64, CaptureSurfaceState.Inspectable);
            return new CaptureResult(CaptureSurfaceState.Inspectable, new CapturedFrame(meta, pixels), "captured_test");
        });

        var classifier = new CountingClassifier(0.25);
        using var orchestrator = new SessionAgentOrchestrator(
            schedule,
            registry,
            capture,
            new BoundedDropOldestQueue<CapturedFrame>(2),
            classifier,
            new DecisionEngine(new DecisionConfig(0.85, 3, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(3))),
            new ProcessController(new NoOpInspector()),
            new FakeAuditStore());

        await orchestrator.TickAsync(proc, T0);
        Assert.Equal(1, classifier.CallCount);
        Assert.Contains("captured_test", orchestrator.LastTelemetry!.CaptureStatus);

        await orchestrator.TickAsync(proc, T0.AddSeconds(1));
        Assert.Equal(1, classifier.CallCount);
        Assert.Contains("reused_unchanged_frame", orchestrator.LastTelemetry!.CaptureStatus);
        Assert.Equal(0.25, orchestrator.LastTelemetry.LastScore);
    }

    [Fact]
    public void AdaptiveCadence_SwitchesBetweenIdleAndElevated()
    {
        var idle = TimeSpan.FromMilliseconds(4000);
        var elevated = TimeSpan.FromMilliseconds(1000);

        var idleTelemetry = new OrchestratorTelemetry("chrome", 2908, "Graceful Close Only", "ok", 0.20, 0.85, 0, 3, null, "below_threshold", 1, false);
        var highScoreTelemetry = idleTelemetry with { LastScore = 0.65 };
        var confirmingTelemetry = idleTelemetry with { LastScore = 0.20, ConsecutivePositives = 1 };
        var graceTelemetry = idleTelemetry with { LastScore = 0.20, ConsecutivePositives = 0, GracePeriodActive = true };

        Assert.Equal(idle, MonitoringHost.ComputeNextCadence(idleTelemetry, idle, elevated));
        Assert.Equal(elevated, MonitoringHost.ComputeNextCadence(highScoreTelemetry, idle, elevated));
        Assert.Equal(elevated, MonitoringHost.ComputeNextCadence(confirmingTelemetry, idle, elevated));
        Assert.Equal(elevated, MonitoringHost.ComputeNextCadence(graceTelemetry, idle, elevated));
    }
}
