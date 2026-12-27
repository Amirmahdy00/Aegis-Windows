using Aegis.Capture;
using Aegis.Inference;
using Aegis.Policy;
using Aegis.ProcessControl;
using Aegis.SharedContracts;
using Aegis.Storage;

namespace Aegis.SessionAgent;

/// <summary>
/// Live, non-sensitive telemetry snapshot from the most recent tick for UI display.
/// Contains NO pixels, screenshots, window titles, URLs, or embeddings.
/// </summary>
public sealed record OrchestratorTelemetry(
    string? MatchedPolicyId,
    int? MatchedProcessId,
    string EnforcementMode,
    string CaptureStatus,
    double? LastScore,
    double Threshold,
    int ConsecutivePositives,
    int ConfirmationCount,
    string? ClassifierError,
    string DecisionReason,
    int InspectedWindowCount = 0,
    bool GracePeriodActive = false);

/// <summary>
/// Per-user session orchestrator tying together schedule state, target validation,
/// optional read-only window discovery (inspecting ALL eligible visible windows of the target PID,
/// largest first — including popup/media viewers), window-specific capture, in-memory unchanged-frame
/// skipping, Motion ROI with Uniform Border Auto-Crop fallback, bounded drop-oldest queue,
/// fail-closed inference, stateful decision engine, handle-revalidated process control,
/// and metadata-only audit logging.
/// </summary>
public sealed class SessionAgentOrchestrator : IDisposable
{
    private const int MinInspectableDimension = 100;

    private readonly record struct WindowFrameCacheKey(int ProcessId, IntPtr Handle, int Width, int Height);

    private sealed class CachedWindowFrame
    {
        public byte[] Signature { get; }
        public byte[] MotionGrid { get; }
        public int InspectedTicks { get; }
        public double ConfidenceScore { get; }
        public ClassifierStatus Status { get; }
        public string? OpaqueErrorCode { get; }

        public CachedWindowFrame(
            byte[] signature,
            byte[] motionGrid,
            int inspectedTicks,
            double confidenceScore,
            ClassifierStatus status,
            string? opaqueErrorCode)
        {
            Signature = signature;
            MotionGrid = motionGrid;
            InspectedTicks = inspectedTicks;
            ConfidenceScore = confidenceScore;
            Status = status;
            OpaqueErrorCode = opaqueErrorCode;
        }

        public void Clear()
        {
            Array.Clear(Signature, 0, Signature.Length);
            Array.Clear(MotionGrid, 0, MotionGrid.Length);
        }
    }

    private readonly ScheduleEngine _scheduleEngine;
    private readonly TargetRegistry _targetRegistry;
    private readonly IWindowCaptureAdapter _captureAdapter;
    private readonly BoundedDropOldestQueue<CapturedFrame> _queue;
    private readonly IContentClassifier _classifier;
    private readonly DecisionEngine _decisionEngine;
    private readonly IProcessController _processController;
    private readonly IAuditStore _auditStore;
    private readonly IWindowDiscovery? _windowDiscovery;

    private readonly Dictionary<WindowFrameCacheKey, CachedWindowFrame> _frameCache = new();
    private readonly object _frameCacheGate = new();
    private bool _lastScheduleActive;

    public SessionAgentOrchestrator(
        ScheduleEngine scheduleEngine,
        TargetRegistry targetRegistry,
        IWindowCaptureAdapter captureAdapter,
        BoundedDropOldestQueue<CapturedFrame> queue,
        IContentClassifier classifier,
        DecisionEngine decisionEngine,
        IProcessController processController,
        IAuditStore auditStore,
        IWindowDiscovery? windowDiscovery = null)
    {
        _scheduleEngine = scheduleEngine;
        _targetRegistry = targetRegistry;
        _captureAdapter = captureAdapter;
        _queue = queue;
        _classifier = classifier;
        _decisionEngine = decisionEngine;
        _processController = processController;
        _auditStore = auditStore;
        _windowDiscovery = windowDiscovery;
    }

    public HealthState CurrentHealth { get; private set; } = new(
        ComponentHealth.Stopped,
        ScheduleActive: false,
        ModelReady: false,
        CaptureInspectable: false,
        DroppedQueueFrames: 0,
        StatusCode: "initialized",
        UpdatedAtUtc: DateTimeOffset.UtcNow);

    public OrchestratorTelemetry? LastTelemetry { get; private set; }

    public IReadOnlyList<ProcessInstanceId> FindMatchingCandidates(IReadOnlyList<ProcessInstanceId> candidates)
    {
        if (candidates.Count == 0)
            return Array.Empty<ProcessInstanceId>();

        var ranked = new List<(ProcessInstanceId Instance, int WindowCount, long MaxArea)>();
        foreach (var candidate in candidates)
        {
            var check = _targetRegistry.ValidateCandidate(candidate);
            if (!check.IsMatch)
                continue;

            var eligibleCount = 0;
            long maxArea = 0;
            if (_windowDiscovery is not null)
            {
                var eligible = GetEligibleWindows(candidate.ProcessId);
                eligibleCount = eligible.Count;
                maxArea = eligible.Count > 0 ? eligible[0].Area : 0;
            }

            ranked.Add((candidate, eligibleCount, maxArea));
        }

        if (ranked.Count == 0)
            return Array.Empty<ProcessInstanceId>();

        return ranked
            .OrderByDescending(x => x.WindowCount > 0)
            .ThenByDescending(x => x.MaxArea)
            .ThenByDescending(x => x.WindowCount)
            .ThenBy(x => x.Instance.ProcessId)
            .Select(x => x.Instance)
            .ToList();
    }

    /// <summary>
    /// Filters matching candidates so that when a target executable has multiple processes
    /// (e.g., Chrome's multi-process model) and at least one PID has an eligible visible window,
    /// background helper PIDs without eligible windows are skipped for that tick.
    /// </summary>
    public IReadOnlyList<ProcessInstanceId> SelectCandidatesForTick(IReadOnlyList<ProcessInstanceId> candidates)
    {
        var matched = FindMatchingCandidates(candidates);
        if (matched.Count <= 1 || _windowDiscovery is null)
            return matched;

        var selected = new List<ProcessInstanceId>();
        var groupedByPath = matched.GroupBy(c => TargetRegistry.NormalizePath(c.NormalizedPath), StringComparer.OrdinalIgnoreCase);
        foreach (var group in groupedByPath)
        {
            var windowed = group
                .Where(c => GetEligibleWindows(c.ProcessId).Count > 0)
                .ToList();

            if (windowed.Count > 0)
            {
                selected.AddRange(windowed);
            }
            else
            {
                selected.Add(group.First());
            }
        }

        return selected;
    }

    private IReadOnlyList<DiscoveredWindow> GetEligibleWindows(int processId)
    {
        if (_windowDiscovery is null)
            return Array.Empty<DiscoveredWindow>();

        return _windowDiscovery.EnumerateWindowsForProcess(processId)
            .Where(w => w.IsVisible && !w.IsMinimized &&
                        ((w.Width == 0 && w.Height == 0) ||
                         (w.Width >= MinInspectableDimension && w.Height >= MinInspectableDimension)))
            .OrderByDescending(w => w.Area)
            .ToList();
    }

    public async Task<EnforcementDecision> TickAsync(
        ProcessInstanceId candidateInstance,
        DateTimeOffset nowUtc,
        TimeSpan? expectedElapsed = null,
        CancellationToken cancellationToken = default)
    {
        var sched = _scheduleEngine.Evaluate(nowUtc, expectedElapsed);
        if (sched.ClockJumpDetected)
        {
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.ClockJumpDetected, sched.ReasonCode));
        }
        if (sched.DstAdjusted)
        {
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.DstAdjustment, sched.ReasonCode));
        }

        if (sched.IsActive != _lastScheduleActive)
        {
            _auditStore.Append(new AuditEvent(
                Guid.NewGuid(),
                nowUtc,
                sched.IsActive ? AuditEventType.ScheduleEnter : AuditEventType.ScheduleExit,
                sched.ReasonCode));
            _lastScheduleActive = sched.IsActive;
        }

        if (!sched.IsActive)
        {
            _captureAdapter.Stop();
            _queue.Clear();
            ClearFrameCache();
            _decisionEngine.Reset();
            UpdateHealth(ComponentHealth.Healthy, false, _classifier.IsModelReady, false, "schedule_inactive", nowUtc);
            UpdateTelemetry(null, null, "n/a", "stopped", null, null, "schedule_inactive", 0, 0, false);
            return new EnforcementDecision(EnforcementAction.None, null, "schedule_inactive", nowUtc, FailClosed: true);
        }

        var match = _targetRegistry.ValidateCandidate(candidateInstance);
        if (!match.IsMatch || match.MatchedPolicy is null)
        {
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.TargetRejected, match.ReasonCode, ProcessId: candidateInstance.ProcessId));
            UpdateTelemetry(null, candidateInstance.ProcessId, "none", "skipped", null, null, match.ReasonCode, 0, 0, false);
            return new EnforcementDecision(EnforcementAction.None, null, match.ReasonCode, nowUtc, FailClosed: true);
        }

        var policy = match.MatchedPolicy;
        var enforcementMode = policy.AllowSingleProcessTermination ? "Single-Process Terminate (Opt-In)" : "Graceful Close Only";

        IReadOnlyList<DiscoveredWindow> eligibleWindows = Array.Empty<DiscoveredWindow>();
        if (_windowDiscovery is not null)
        {
            var windows = _windowDiscovery.EnumerateWindowsForProcess(candidateInstance.ProcessId);
            eligibleWindows = windows
                .Where(w => w.IsVisible && !w.IsMinimized &&
                            ((w.Width == 0 && w.Height == 0) ||
                             (w.Width >= MinInspectableDimension && w.Height >= MinInspectableDimension)))
                .OrderByDescending(w => w.Area)
                .ToList();

            if (eligibleWindows.Count == 0)
            {
                var reason = windows.Count == 0
                    ? "not_inspectable_no_window"
                    : "not_inspectable_minimized_or_hidden";
                // Never increment or leak confirmations on non-inspectable surfaces.
                var existingCount = _decisionEngine.GetConsecutivePositives(policy.PolicyId, candidateInstance);
                var existingGrace = _decisionEngine.IsGracePeriodActiveFor(policy.PolicyId, candidateInstance);
                _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.CaptureNotInspectable, reason, policy.PolicyId, candidateInstance.ProcessId));
                UpdateHealth(ComponentHealth.DegradedFailClosed, true, _classifier.IsModelReady, false, reason, nowUtc);
                UpdateTelemetry(policy.PolicyId, candidateInstance.ProcessId, enforcementMode, reason, null, null, reason, 0, existingCount, existingGrace);
                return new EnforcementDecision(EnforcementAction.None, null, reason, nowUtc, FailClosed: true);
            }
        }

        if (!_classifier.IsModelReady)
        {
            _captureAdapter.Stop();
            _queue.Clear();
            ClearFrameCache();
            _decisionEngine.Reset();
            var modelError = _classifier is OnnxContentClassifier onnx ? onnx.StatusReason : "model_missing_fail_closed";
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.ModelUnavailable, "model_missing_fail_closed", policy.PolicyId));
            UpdateHealth(ComponentHealth.DegradedFailClosed, true, false, false, "model_unavailable", nowUtc);
            UpdateTelemetry(policy.PolicyId, candidateInstance.ProcessId, enforcementMode, "skipped", null, modelError, "model_unavailable_fail_closed", eligibleWindows.Count, 0, false);
            return new EnforcementDecision(EnforcementAction.None, null, "model_unavailable_fail_closed", nowUtc, FailClosed: true);
        }

        InferenceScore? bestScore = null;
        string lastCaptureStatus = "not_inspectable_minimized_or_hidden";
        var inspectedCount = 0;

        if (_captureAdapter is Win32WindowCaptureAdapter win32Adapter && eligibleWindows.Count > 0)
        {
            foreach (var win in eligibleWindows)
            {
                var capture = await win32Adapter.CaptureWindowHandleAsync(candidateInstance, win.Handle, cancellationToken)
                    .ConfigureAwait(false);
                lastCaptureStatus = capture.ReasonCode;

                if (capture.SurfaceState != CaptureSurfaceState.Inspectable || capture.Frame is null)
                    continue;

                if (_queue.Enqueue(capture.Frame))
                {
                    _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.QueueDroppedOldest, "drop_oldest_backpressure"));
                }

                if (!_queue.TryDequeue(out var nextFrame) || nextFrame is null)
                    continue;

                var (winScore, reused, roiLabel) = await ClassifyOrReuseAsync(nextFrame, win.Handle, nowUtc, cancellationToken)
                    .ConfigureAwait(false);
                lastCaptureStatus = reused
                    ? $"reused_unchanged_frame [{nextFrame.Metadata.Width}x{nextFrame.Metadata.Height}]"
                    : $"{capture.ReasonCode} {roiLabel}";
                inspectedCount++;

                if (bestScore is null)
                {
                    bestScore = winScore;
                }
                else if (winScore.Status == ClassifierStatus.Ok &&
                         (bestScore.Status != ClassifierStatus.Ok || winScore.ConfidenceScore > bestScore.ConfidenceScore))
                {
                    bestScore = winScore;
                }
            }
        }
        else
        {
            var capture = await _captureAdapter.CaptureTargetWindowAsync(candidateInstance, cancellationToken)
                .ConfigureAwait(false);
            lastCaptureStatus = capture.ReasonCode;

            if (capture.SurfaceState != CaptureSurfaceState.Inspectable || capture.Frame is null)
            {
                var existingCount = _decisionEngine.GetConsecutivePositives(policy.PolicyId, candidateInstance);
                var existingGrace = _decisionEngine.IsGracePeriodActiveFor(policy.PolicyId, candidateInstance);
                _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.CaptureNotInspectable, capture.ReasonCode, policy.PolicyId, candidateInstance.ProcessId));
                UpdateHealth(ComponentHealth.DegradedFailClosed, true, true, false, capture.ReasonCode, nowUtc);
                UpdateTelemetry(policy.PolicyId, candidateInstance.ProcessId, enforcementMode, capture.ReasonCode, null, null, capture.ReasonCode, 0, existingCount, existingGrace);
                return new EnforcementDecision(EnforcementAction.None, null, capture.ReasonCode, nowUtc, FailClosed: true);
            }

            if (_queue.Enqueue(capture.Frame))
            {
                _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.QueueDroppedOldest, "drop_oldest_backpressure"));
            }

            if (!_queue.TryDequeue(out var nextFrame) || nextFrame is null)
            {
                var existingCount = _decisionEngine.GetConsecutivePositives(policy.PolicyId, candidateInstance);
                var existingGrace = _decisionEngine.IsGracePeriodActiveFor(policy.PolicyId, candidateInstance);
                UpdateHealth(ComponentHealth.Healthy, true, true, true, "queue_empty", nowUtc);
                UpdateTelemetry(policy.PolicyId, candidateInstance.ProcessId, enforcementMode, capture.ReasonCode, null, null, "queue_empty", 0, existingCount, existingGrace);
                return new EnforcementDecision(EnforcementAction.None, null, "queue_empty", nowUtc);
            }

            var (singleScore, reused, roiLabel) = await ClassifyOrReuseAsync(nextFrame, IntPtr.Zero, nowUtc, cancellationToken)
                .ConfigureAwait(false);
            lastCaptureStatus = reused
                ? $"reused_unchanged_frame [{nextFrame.Metadata.Width}x{nextFrame.Metadata.Height}]"
                : $"{capture.ReasonCode} {roiLabel}";
            bestScore = singleScore;
            inspectedCount = 1;
        }

        if (bestScore is null)
        {
            var existingCount = _decisionEngine.GetConsecutivePositives(policy.PolicyId, candidateInstance);
            var existingGrace = _decisionEngine.IsGracePeriodActiveFor(policy.PolicyId, candidateInstance);
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.CaptureNotInspectable, lastCaptureStatus, policy.PolicyId, candidateInstance.ProcessId));
            UpdateHealth(ComponentHealth.DegradedFailClosed, true, true, false, lastCaptureStatus, nowUtc);
            UpdateTelemetry(policy.PolicyId, candidateInstance.ProcessId, enforcementMode, lastCaptureStatus, null, null, lastCaptureStatus, 0, existingCount, existingGrace);
            return new EnforcementDecision(EnforcementAction.None, null, lastCaptureStatus, nowUtc, FailClosed: true);
        }

        var requireSigner = !string.IsNullOrWhiteSpace(policy.RequiredSignerThumbprint);
        var decision = _decisionEngine.Evaluate(
            bestScore,
            sched.IsActive,
            nowUtc,
            requireSigner,
            policy.AllowSingleProcessTermination,
            policy.PolicyId);

        if (decision.FailClosed)
        {
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.DecisionSuppressedFailClosed, decision.ReasonCode, policy.PolicyId));
        }

        var finalReason = decision.ReasonCode;
        if (decision.Action != EnforcementAction.None && decision.TargetInstance is not null)
        {
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.ProcessActionAttempted, decision.ReasonCode, policy.PolicyId, decision.TargetInstance.ProcessId));
            var result = _processController.Execute(
                decision.TargetInstance,
                decision.Action,
                requireSigner,
                policy.AllowSingleProcessTermination);

            finalReason = $"{decision.ReasonCode} -> {result.ReasonCode}";
            _auditStore.Append(new AuditEvent(
                Guid.NewGuid(),
                nowUtc,
                result.Executed ? AuditEventType.ProcessActionCompleted : AuditEventType.ProcessActionRejectedIdentity,
                result.ReasonCode,
                policy.PolicyId,
                decision.TargetInstance.ProcessId));
        }

        var confirmedCount = _decisionEngine.GetConsecutivePositives(policy.PolicyId, candidateInstance);
        var graceActive = _decisionEngine.IsGracePeriodActiveFor(policy.PolicyId, candidateInstance);

        UpdateTelemetry(
            policy.PolicyId,
            candidateInstance.ProcessId,
            enforcementMode,
            lastCaptureStatus,
            bestScore.Status == ClassifierStatus.Ok ? bestScore.ConfidenceScore : null,
            bestScore.OpaqueErrorCode,
            finalReason,
            inspectedCount,
            confirmedCount,
            graceActive);

        UpdateHealth(ComponentHealth.Healthy, true, true, true, decision.ReasonCode, nowUtc);
        return decision;
    }

    private async Task<(InferenceScore Score, bool Reused, string RoiLabel)> ClassifyOrReuseAsync(
        CapturedFrame frame,
        IntPtr windowHandle,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        var width = frame.Metadata.Width;
        var height = frame.Metadata.Height;
        var key = new WindowFrameCacheKey(
            frame.Metadata.InstanceId.ProcessId,
            windowHandle,
            width,
            height);

        var signature = Win32WindowCaptureAdapter.ComputeGrayscaleSignature(frame.Buffer.Span, width, height);

        CachedWindowFrame? cached;
        lock (_frameCacheGate)
        {
            _frameCache.TryGetValue(key, out cached);
        }

        if (cached is not null &&
            cached.Status == ClassifierStatus.Ok &&
            Win32WindowCaptureAdapter.IsFrameUnchanged(cached.Signature, signature))
        {
            Array.Clear(signature, 0, signature.Length);
            frame.Dispose();
            var reusedScore = new InferenceScore(
                Guid.NewGuid(),
                frame.Metadata.InstanceId,
                nowUtc,
                nowUtc,
                cached.ConfidenceScore,
                cached.Status,
                cached.OpaqueErrorCode);
            return (reusedScore, true, "roi=reused");
        }

        var motionGrid = Win32WindowCaptureAdapter.ComputeMotionGrid(frame.Buffer.Span, width, height);
        var nextInspectedTick = (cached?.InspectedTicks ?? 0) + 1;
        var forceFullBorderCrop = (nextInspectedTick % Win32WindowCaptureAdapter.PeriodicFullScanInterval) == 0;

        string roiLabel;
        if (!forceFullBorderCrop &&
            cached is not null &&
            Win32WindowCaptureAdapter.TryComputeMotionRoi(cached.MotionGrid, motionGrid, width, height, out var motionRoi))
        {
            frame.RegionOfInterest = motionRoi;
            roiLabel = $"roi=motion {motionRoi.Width}x{motionRoi.Height}";
        }
        else if (ImagePreprocessor.TryFindContentBounds(
            frame.Buffer.Span,
            width,
            height,
            isBgra: true,
            out var cropX,
            out var cropY,
            out var cropW,
            out var cropH))
        {
            frame.RegionOfInterest = new CropRect(cropX, cropY, cropW, cropH);
            roiLabel = $"roi=crop {cropW}x{cropH}";
        }
        else
        {
            frame.RegionOfInterest = null;
            roiLabel = "roi=full";
        }

        var score = await _classifier.ClassifyAsync(frame, nowUtc, cancellationToken).ConfigureAwait(false);
        if (score.Status == ClassifierStatus.Ok)
        {
            lock (_frameCacheGate)
            {
                if (_frameCache.TryGetValue(key, out var oldEntry))
                {
                    oldEntry.Clear();
                }
                _frameCache[key] = new CachedWindowFrame(
                    signature,
                    motionGrid,
                    nextInspectedTick,
                    score.ConfidenceScore,
                    score.Status,
                    score.OpaqueErrorCode);
            }
        }
        else
        {
            Array.Clear(signature, 0, signature.Length);
            Array.Clear(motionGrid, 0, motionGrid.Length);
            lock (_frameCacheGate)
            {
                if (_frameCache.Remove(key, out var oldEntry))
                {
                    oldEntry.Clear();
                }
            }
        }

        return (score, false, roiLabel);
    }

    public void ClearFrameCache()
    {
        lock (_frameCacheGate)
        {
            foreach (var entry in _frameCache.Values)
            {
                entry.Clear();
            }
            _frameCache.Clear();
        }
    }

    public void StopCapture()
    {
        _captureAdapter.Stop();
        _queue.Clear();
        ClearFrameCache();
        _decisionEngine.Reset();
        UpdateHealth(ComponentHealth.Stopped, false, _classifier.IsModelReady, false, "stopped", DateTimeOffset.UtcNow);
    }

    public void Dispose()
    {
        ClearFrameCache();
    }

    private void UpdateHealth(ComponentHealth overall, bool schedActive, bool modelReady, bool inspectable, string statusCode, DateTimeOffset nowUtc)
    {
        CurrentHealth = new HealthState(overall, schedActive, modelReady, inspectable, _queue.DroppedCount, statusCode, nowUtc);
    }

    private void UpdateTelemetry(
        string? policyId,
        int? processId,
        string enforcementMode,
        string captureStatus,
        double? score,
        string? classifierError,
        string decisionReason,
        int inspectedWindowCount,
        int consecutivePositives,
        bool gracePeriodActive)
    {
        LastTelemetry = new OrchestratorTelemetry(
            policyId,
            processId,
            enforcementMode,
            captureStatus,
            score,
            _decisionEngine.PositiveThreshold,
            consecutivePositives,
            _decisionEngine.ConfirmationCount,
            classifierError,
            decisionReason,
            inspectedWindowCount,
            gracePeriodActive);
    }
}
