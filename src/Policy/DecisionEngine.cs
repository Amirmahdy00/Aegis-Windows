using Aegis.SharedContracts;

namespace Aegis.Policy;

public sealed record DecisionConfig(
    double PositiveThreshold,
    int ConfirmationCount,
    TimeSpan MaxFrameAge,
    TimeSpan GracePeriod,
    bool AllowSingleProcessTermination = false);

public readonly record struct ConfirmationKey(
    string PolicyId,
    int ProcessId,
    DateTimeOffset CreationTimeUtc);

/// <summary>
/// Stateful enforcement decision engine requiring:
/// - Active schedule window
/// - Healthy classifier (fail closed on ModelUnavailable / Error / invalid score)
/// - Fresh, distinct frames above threshold
/// - Bounded sliding-window confirmation tracking (size = ConfirmationCount + 1)
///   with gradual decay strictly isolated per (PolicyId, Pid, CreationTimeUtc)
/// - Immediate enforcement when GracePeriod &lt;= 0, or grace period completion with revalidation
/// </summary>
public sealed class DecisionEngine
{
    private sealed class InstanceDecisionState
    {
        public ProcessInstanceId? BoundInstance { get; set; }
        public Queue<bool> RecentOutcomes { get; } = new();
        public int ConsecutivePositives { get; set; }
        public DateTimeOffset? GraceStartedAtUtc { get; set; }
        public HashSet<Guid> SeenFrameIds { get; } = new();

        public void RecordOutcome(bool isPositive, int requiredConfirmations)
        {
            var effectiveRequired = Math.Max(1, requiredConfirmations);
            var windowSize = effectiveRequired + 1;

            RecentOutcomes.Enqueue(isPositive);
            while (RecentOutcomes.Count > windowSize)
            {
                RecentOutcomes.Dequeue();
            }

            var positives = 0;
            foreach (var outcome in RecentOutcomes)
            {
                if (outcome)
                    positives++;
            }

            ConsecutivePositives = Math.Min(effectiveRequired, positives);
        }

        public void Reset()
        {
            BoundInstance = null;
            RecentOutcomes.Clear();
            ConsecutivePositives = 0;
            GraceStartedAtUtc = null;
            SeenFrameIds.Clear();
        }
    }

    private readonly DecisionConfig _config;
    private readonly Dictionary<ConfirmationKey, InstanceDecisionState> _states = new();
    private ConfirmationKey? _lastKey;

    public DecisionEngine(DecisionConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
    }

    public ProcessInstanceId? BoundInstance =>
        _lastKey is ConfirmationKey key && _states.TryGetValue(key, out var state)
            ? state.BoundInstance
            : null;

    public int ConsecutivePositives =>
        _lastKey is ConfirmationKey key && _states.TryGetValue(key, out var state)
            ? state.ConsecutivePositives
            : 0;

    public bool IsGracePeriodActive =>
        _lastKey is ConfirmationKey key && _states.TryGetValue(key, out var state) && state.GraceStartedAtUtc is not null;

    public bool AnyGracePeriodActive => _states.Values.Any(s => s.GraceStartedAtUtc is not null);

    public double PositiveThreshold => _config.PositiveThreshold;
    public int ConfirmationCount => _config.ConfirmationCount;
    public bool DefaultAllowSingleProcessTermination => _config.AllowSingleProcessTermination;

    public int GetConsecutivePositives(string? policyId, ProcessInstanceId instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var key = CreateKey(policyId, instance);
        return _states.TryGetValue(key, out var state) ? state.ConsecutivePositives : 0;
    }

    public bool IsGracePeriodActiveFor(string? policyId, ProcessInstanceId instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var key = CreateKey(policyId, instance);
        return _states.TryGetValue(key, out var state) && state.GraceStartedAtUtc is not null;
    }

    public void Reset()
    {
        _states.Clear();
        _lastKey = null;
    }

    public void ResetInstance(string? policyId, ProcessInstanceId instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var key = CreateKey(policyId, instance);
        _states.Remove(key);
        if (_lastKey == key)
            _lastKey = null;
    }

    public EnforcementDecision Evaluate(
        InferenceScore score,
        bool scheduleActive,
        DateTimeOffset nowUtc,
        bool requireSignerMatch = false,
        bool? allowSingleProcessTerminationOverride = null,
        string? policyId = null)
    {
        ArgumentNullException.ThrowIfNull(score);

        if (!scheduleActive)
        {
            Reset();
            return new EnforcementDecision(EnforcementAction.None, null, "schedule_inactive", nowUtc, FailClosed: true);
        }

        var key = CreateKey(policyId, score.InstanceId);
        if (score.Status != ClassifierStatus.Ok)
        {
            ResetInstance(policyId, score.InstanceId);
            return new EnforcementDecision(
                EnforcementAction.None,
                null,
                score.Status == ClassifierStatus.ModelUnavailable ? "model_unavailable_fail_closed" : "classifier_error_fail_closed",
                nowUtc,
                FailClosed: true);
        }

        if (!double.IsFinite(score.ConfidenceScore))
        {
            ResetInstance(policyId, score.InstanceId);
            return new EnforcementDecision(
                EnforcementAction.None,
                null,
                "invalid_score_fail_closed",
                nowUtc,
                FailClosed: true);
        }

        if (nowUtc - score.CapturedAtUtc > _config.MaxFrameAge)
        {
            return new EnforcementDecision(EnforcementAction.None, null, "stale_frame_rejected", nowUtc, FailClosed: true);
        }

        if (!_states.TryGetValue(key, out var state))
        {
            state = new InstanceDecisionState();
            _states[key] = state;
        }

        _lastKey = key;

        if (!state.SeenFrameIds.Add(score.FrameId))
        {
            return new EnforcementDecision(EnforcementAction.None, state.BoundInstance, "duplicate_frame_ignored", nowUtc);
        }

        if (state.BoundInstance is not null && !state.BoundInstance.Matches(score.InstanceId, requireSignerMatch))
        {
            state.Reset();
            state.SeenFrameIds.Add(score.FrameId);
        }

        var requiredConfirmations = Math.Max(1, _config.ConfirmationCount);

        if (score.ConfidenceScore < _config.PositiveThreshold)
        {
            state.RecordOutcome(isPositive: false, requiredConfirmations);
            if (state.ConsecutivePositives < requiredConfirmations)
            {
                state.GraceStartedAtUtc = null;
            }
            if (state.ConsecutivePositives == 0)
            {
                state.BoundInstance = null;
            }
            return new EnforcementDecision(EnforcementAction.None, null, "below_threshold", nowUtc);
        }

        state.BoundInstance = score.InstanceId;
        state.RecordOutcome(isPositive: true, requiredConfirmations);

        if (state.ConsecutivePositives < requiredConfirmations)
        {
            return new EnforcementDecision(EnforcementAction.None, state.BoundInstance, "awaiting_confirmation", nowUtc);
        }

        if (_config.GracePeriod > TimeSpan.Zero)
        {
            if (state.GraceStartedAtUtc is null)
            {
                state.GraceStartedAtUtc = nowUtc;
                return new EnforcementDecision(EnforcementAction.None, state.BoundInstance, "grace_period_started", nowUtc);
            }

            if (nowUtc - state.GraceStartedAtUtc.Value < _config.GracePeriod)
            {
                return new EnforcementDecision(EnforcementAction.None, state.BoundInstance, "grace_period_active", nowUtc);
            }
        }

        var allowTerminate = allowSingleProcessTerminationOverride ?? _config.AllowSingleProcessTermination;
        var action = allowTerminate
            ? EnforcementAction.TerminateSingleProcess
            : EnforcementAction.RequestGracefulClose;

        return new EnforcementDecision(action, state.BoundInstance, "confirmed_enforcement", nowUtc);
    }

    private static ConfirmationKey CreateKey(string? policyId, ProcessInstanceId instance)
    {
        var scope = !string.IsNullOrWhiteSpace(policyId)
            ? policyId.Trim().ToUpperInvariant()
            : instance.NormalizedPath.Trim().ToUpperInvariant();
        return new ConfirmationKey(scope, instance.ProcessId, instance.CreationTimeUtc);
    }
}
