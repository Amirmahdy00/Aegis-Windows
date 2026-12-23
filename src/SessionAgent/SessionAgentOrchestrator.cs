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
    string DecisionReason);

/// <summary>
/// Per-user session orchestrator tying together schedule state, target validation,
/// optional read-only window discovery, window-specific capture, bounded drop-oldest queue,
/// fail-closed inference, stateful decision engine, handle-revalidated process control,
/// and metadata-only audit logging.
/// </summary>
public sealed class SessionAgentOrchestrator
{
    private readonly ScheduleEngine _scheduleEngine;
    private readonly TargetRegistry _targetRegistry;
    private readonly IWindowCaptureAdapter _captureAdapter;
    private readonly BoundedDropOldestQueue<CapturedFrame> _queue;
    private readonly IContentClassifier _classifier;
    private readonly DecisionEngine _decisionEngine;
    private readonly IProcessController _processController;
    private readonly IAuditStore _auditStore;
    private readonly IWindowDiscovery? _windowDiscovery;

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

        var matched = new List<ProcessInstanceId>();
        foreach (var candidate in candidates)
        {
            var check = _targetRegistry.ValidateCandidate(candidate);
            if (check.IsMatch)
                matched.Add(candidate);
        }

        return matched;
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
            _decisionEngine.Reset();
            UpdateHealth(ComponentHealth.Healthy, false, _classifier.IsModelReady, false, "schedule_inactive", nowUtc);
            UpdateTelemetry(null, null, "n/a", "stopped", null, null, "schedule_inactive");
            return new EnforcementDecision(EnforcementAction.None, null, "schedule_inactive", nowUtc, FailClosed: true);
        }

        var match = _targetRegistry.ValidateCandidate(candidateInstance, _decisionEngine.BoundInstance);
        if (!match.IsMatch || match.MatchedPolicy is null)
        {
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.TargetRejected, match.ReasonCode, ProcessId: candidateInstance.ProcessId));
            UpdateTelemetry(null, candidateInstance.ProcessId, "none", "skipped", null, null, match.ReasonCode);
            return new EnforcementDecision(EnforcementAction.None, null, match.ReasonCode, nowUtc, FailClosed: true);
        }

        var policy = match.MatchedPolicy;
        var enforcementMode = policy.AllowSingleProcessTermination ? "Single-Process Terminate (Opt-In)" : "Graceful Close Only";

        if (_windowDiscovery is not null)
        {
            var windows = _windowDiscovery.EnumerateWindowsForProcess(candidateInstance.ProcessId);
            var hasInspectableWindow = windows.Any(w => w.IsVisible && !w.IsMinimized);
            if (!hasInspectableWindow)
            {
                var reason = windows.Count == 0
                    ? "not_inspectable_no_window"
                    : "not_inspectable_minimized_or_hidden";
                _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.CaptureNotInspectable, reason, policy.PolicyId, candidateInstance.ProcessId));
                UpdateHealth(ComponentHealth.DegradedFailClosed, true, _classifier.IsModelReady, false, reason, nowUtc);
                UpdateTelemetry(policy.PolicyId, candidateInstance.ProcessId, enforcementMode, reason, null, null, reason);
                return new EnforcementDecision(EnforcementAction.None, null, reason, nowUtc, FailClosed: true);
            }
        }

        if (!_classifier.IsModelReady)
        {
            _captureAdapter.Stop();
            _queue.Clear();
            _decisionEngine.Reset();
            var modelError = _classifier is OnnxContentClassifier onnx ? onnx.StatusReason : "model_missing_fail_closed";
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.ModelUnavailable, "model_missing_fail_closed", policy.PolicyId));
            UpdateHealth(ComponentHealth.DegradedFailClosed, true, false, false, "model_unavailable", nowUtc);
            UpdateTelemetry(policy.PolicyId, candidateInstance.ProcessId, enforcementMode, "skipped", null, modelError, "model_unavailable_fail_closed");
            return new EnforcementDecision(EnforcementAction.None, null, "model_unavailable_fail_closed", nowUtc, FailClosed: true);
        }

        var capture = await _captureAdapter.CaptureTargetWindowAsync(candidateInstance, cancellationToken);
        if (capture.SurfaceState != CaptureSurfaceState.Inspectable || capture.Frame is null)
        {
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.CaptureNotInspectable, capture.ReasonCode, policy.PolicyId, candidateInstance.ProcessId));
            UpdateHealth(ComponentHealth.DegradedFailClosed, true, true, false, capture.ReasonCode, nowUtc);
            UpdateTelemetry(policy.PolicyId, candidateInstance.ProcessId, enforcementMode, capture.ReasonCode, null, null, capture.ReasonCode);
            return new EnforcementDecision(EnforcementAction.None, null, capture.ReasonCode, nowUtc, FailClosed: true);
        }

        if (_queue.Enqueue(capture.Frame))
        {
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.QueueDroppedOldest, "drop_oldest_backpressure"));
        }

        if (!_queue.TryDequeue(out var nextFrame) || nextFrame is null)
        {
            UpdateHealth(ComponentHealth.Healthy, true, true, true, "queue_empty", nowUtc);
            UpdateTelemetry(policy.PolicyId, candidateInstance.ProcessId, enforcementMode, capture.ReasonCode, null, null, "queue_empty");
            return new EnforcementDecision(EnforcementAction.None, null, "queue_empty", nowUtc);
        }

        var score = await _classifier.ClassifyAsync(nextFrame, nowUtc, cancellationToken);
        var requireSigner = !string.IsNullOrWhiteSpace(policy.RequiredSignerThumbprint);
        var decision = _decisionEngine.Evaluate(
            score,
            sched.IsActive,
            nowUtc,
            requireSigner,
            policy.AllowSingleProcessTermination);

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

        UpdateTelemetry(
            policy.PolicyId,
            candidateInstance.ProcessId,
            enforcementMode,
            capture.ReasonCode,
            score.Status == ClassifierStatus.Ok ? score.ConfidenceScore : null,
            score.OpaqueErrorCode,
            finalReason);

        UpdateHealth(ComponentHealth.Healthy, true, true, true, decision.ReasonCode, nowUtc);
        return decision;
    }

    public void StopCapture()
    {
        _captureAdapter.Stop();
        _queue.Clear();
        _decisionEngine.Reset();
        UpdateHealth(ComponentHealth.Stopped, false, _classifier.IsModelReady, false, "stopped", DateTimeOffset.UtcNow);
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
        string decisionReason)
    {
        LastTelemetry = new OrchestratorTelemetry(
            policyId,
            processId,
            enforcementMode,
            captureStatus,
            score,
            _decisionEngine.PositiveThreshold,
            _decisionEngine.ConsecutivePositives,
            _decisionEngine.ConfirmationCount,
            classifierError,
            decisionReason);
    }
}
