using Aegis.Capture;
using Aegis.Inference;
using Aegis.Policy;
using Aegis.ProcessControl;
using Aegis.SharedContracts;
using Aegis.Storage;

namespace Aegis.SessionAgent;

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
            return new EnforcementDecision(EnforcementAction.None, null, "schedule_inactive", nowUtc, FailClosed: true);
        }

        var match = _targetRegistry.ValidateCandidate(candidateInstance, _decisionEngine.BoundInstance);
        if (!match.IsMatch || match.MatchedPolicy is null)
        {
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.TargetRejected, match.ReasonCode, ProcessId: candidateInstance.ProcessId));
            return new EnforcementDecision(EnforcementAction.None, null, match.ReasonCode, nowUtc, FailClosed: true);
        }

        if (_windowDiscovery is not null)
        {
            var windows = _windowDiscovery.EnumerateWindowsForProcess(candidateInstance.ProcessId);
            var hasInspectableWindow = windows.Any(w => w.IsVisible && !w.IsMinimized);
            if (!hasInspectableWindow)
            {
                var reason = windows.Count == 0
                    ? "not_inspectable_no_window"
                    : "not_inspectable_minimized_or_hidden";
                _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.CaptureNotInspectable, reason, match.MatchedPolicy.PolicyId, candidateInstance.ProcessId));
                UpdateHealth(ComponentHealth.DegradedFailClosed, true, _classifier.IsModelReady, false, reason, nowUtc);
                return new EnforcementDecision(EnforcementAction.None, null, reason, nowUtc, FailClosed: true);
            }
        }

        if (!_classifier.IsModelReady)
        {
            _captureAdapter.Stop();
            _queue.Clear();
            _decisionEngine.Reset();
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.ModelUnavailable, "model_missing_fail_closed", match.MatchedPolicy.PolicyId));
            UpdateHealth(ComponentHealth.DegradedFailClosed, true, false, false, "model_unavailable", nowUtc);
            return new EnforcementDecision(EnforcementAction.None, null, "model_unavailable_fail_closed", nowUtc, FailClosed: true);
        }

        var capture = await _captureAdapter.CaptureTargetWindowAsync(candidateInstance, cancellationToken);
        if (capture.SurfaceState != CaptureSurfaceState.Inspectable || capture.Frame is null)
        {
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.CaptureNotInspectable, capture.ReasonCode, match.MatchedPolicy.PolicyId, candidateInstance.ProcessId));
            UpdateHealth(ComponentHealth.DegradedFailClosed, true, true, false, capture.ReasonCode, nowUtc);
            return new EnforcementDecision(EnforcementAction.None, null, capture.ReasonCode, nowUtc, FailClosed: true);
        }

        if (_queue.Enqueue(capture.Frame))
        {
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.QueueDroppedOldest, "drop_oldest_backpressure"));
        }

        if (!_queue.TryDequeue(out var nextFrame) || nextFrame is null)
        {
            UpdateHealth(ComponentHealth.Healthy, true, true, true, "queue_empty", nowUtc);
            return new EnforcementDecision(EnforcementAction.None, null, "queue_empty", nowUtc);
        }

        var score = await _classifier.ClassifyAsync(nextFrame, nowUtc, cancellationToken);
        var requireSigner = !string.IsNullOrWhiteSpace(match.MatchedPolicy.RequiredSignerThumbprint);
        var decision = _decisionEngine.Evaluate(score, sched.IsActive, nowUtc, requireSigner);

        if (decision.FailClosed)
        {
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.DecisionSuppressedFailClosed, decision.ReasonCode, match.MatchedPolicy.PolicyId));
        }

        if (decision.Action != EnforcementAction.None && decision.TargetInstance is not null)
        {
            _auditStore.Append(new AuditEvent(Guid.NewGuid(), nowUtc, AuditEventType.ProcessActionAttempted, decision.ReasonCode, match.MatchedPolicy.PolicyId, decision.TargetInstance.ProcessId));
            var result = _processController.Execute(
                decision.TargetInstance,
                decision.Action,
                requireSigner,
                match.MatchedPolicy.AllowSingleProcessTermination);

            _auditStore.Append(new AuditEvent(
                Guid.NewGuid(),
                nowUtc,
                result.Executed ? AuditEventType.ProcessActionCompleted : AuditEventType.ProcessActionRejectedIdentity,
                result.ReasonCode,
                match.MatchedPolicy.PolicyId,
                decision.TargetInstance.ProcessId));
        }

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
}
