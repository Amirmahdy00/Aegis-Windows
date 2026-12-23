using Aegis.SharedContracts;

namespace Aegis.Policy;

public sealed record DecisionConfig(
    double PositiveThreshold,
    int ConfirmationCount,
    TimeSpan MaxFrameAge,
    TimeSpan GracePeriod,
    bool AllowSingleProcessTermination = false);

/// <summary>
/// Stateful enforcement decision engine requiring:
/// - Active schedule window
/// - Healthy classifier (fail closed on ModelUnavailable / Error)
/// - Fresh, distinct frames above threshold
/// - Exact same process instance binding (resets on instance change or schedule deactivation)
/// - Grace period completion with revalidation
/// </summary>
public sealed class DecisionEngine
{
    private readonly DecisionConfig _config;
    private readonly HashSet<Guid> _seenFrameIds = new();
    private ProcessInstanceId? _boundInstance;
    private int _consecutivePositives;
    private DateTimeOffset? _graceStartedAtUtc;

    public DecisionEngine(DecisionConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
    }

    public ProcessInstanceId? BoundInstance => _boundInstance;
    public int ConsecutivePositives => _consecutivePositives;
    public double PositiveThreshold => _config.PositiveThreshold;
    public int ConfirmationCount => _config.ConfirmationCount;
    public bool DefaultAllowSingleProcessTermination => _config.AllowSingleProcessTermination;

    public void Reset()
    {
        _boundInstance = null;
        _consecutivePositives = 0;
        _graceStartedAtUtc = null;
        _seenFrameIds.Clear();
    }

    public EnforcementDecision Evaluate(
        InferenceScore score,
        bool scheduleActive,
        DateTimeOffset nowUtc,
        bool requireSignerMatch = false,
        bool? allowSingleProcessTerminationOverride = null)
    {
        ArgumentNullException.ThrowIfNull(score);

        if (!scheduleActive)
        {
            Reset();
            return new EnforcementDecision(EnforcementAction.None, null, "schedule_inactive", nowUtc, FailClosed: true);
        }

        if (score.Status != ClassifierStatus.Ok)
        {
            Reset();
            return new EnforcementDecision(
                EnforcementAction.None,
                null,
                score.Status == ClassifierStatus.ModelUnavailable ? "model_unavailable_fail_closed" : "classifier_error_fail_closed",
                nowUtc,
                FailClosed: true);
        }

        if (nowUtc - score.CapturedAtUtc > _config.MaxFrameAge)
        {
            return new EnforcementDecision(EnforcementAction.None, null, "stale_frame_rejected", nowUtc, FailClosed: true);
        }

        if (!_seenFrameIds.Add(score.FrameId))
        {
            return new EnforcementDecision(EnforcementAction.None, null, "duplicate_frame_ignored", nowUtc);
        }

        if (_boundInstance is not null && !_boundInstance.Matches(score.InstanceId, requireSignerMatch))
        {
            Reset();
            _seenFrameIds.Add(score.FrameId);
        }

        if (score.ConfidenceScore < _config.PositiveThreshold)
        {
            Reset();
            return new EnforcementDecision(EnforcementAction.None, null, "below_threshold", nowUtc);
        }

        _boundInstance = score.InstanceId;
        _consecutivePositives++;

        if (_consecutivePositives < _config.ConfirmationCount)
        {
            return new EnforcementDecision(EnforcementAction.None, _boundInstance, "awaiting_confirmation", nowUtc);
        }

        if (_graceStartedAtUtc is null)
        {
            _graceStartedAtUtc = nowUtc;
            return new EnforcementDecision(EnforcementAction.None, _boundInstance, "grace_period_started", nowUtc);
        }

        if (nowUtc - _graceStartedAtUtc.Value < _config.GracePeriod)
        {
            return new EnforcementDecision(EnforcementAction.None, _boundInstance, "grace_period_active", nowUtc);
        }

        var allowTerminate = allowSingleProcessTerminationOverride ?? _config.AllowSingleProcessTermination;
        var action = allowTerminate
            ? EnforcementAction.TerminateSingleProcess
            : EnforcementAction.RequestGracefulClose;

        return new EnforcementDecision(action, _boundInstance, "confirmed_enforcement", nowUtc);
    }
}
