namespace Aegis.Core;

public enum ProtectionAction
{
    Continue = 0,
    Monitor = 1,
    CloseApplication = 2
}

public enum DecisionReason
{
    None = 0,
    NonAdultContent = 1,
    UncertainObservation = 2,
    BelowConfidenceThreshold = 3,
    InsufficientConsecutiveFrames = 4,
    CooldownActive = 5,
    AlreadyActionedForTarget = 6,
    ConfirmedAdultContent = 7,
    InvalidObservation = 8
}

public sealed record ProtectionPolicy(
    ProtectionIntensity Intensity,
    double AdultConfidenceThreshold,
    int RequiredConsecutiveFrames,
    TimeSpan MinimumSustainedDuration,
    int MaxUncertainGapFrames,
    TimeSpan CooldownDuration)
{
    public static ProtectionPolicy ForIntensity(ProtectionIntensity intensity) =>
        intensity switch
        {
            ProtectionIntensity.Light => new ProtectionPolicy(
                ProtectionIntensity.Light,
                AdultConfidenceThreshold: 0.90d,
                RequiredConsecutiveFrames: 4,
                MinimumSustainedDuration: TimeSpan.FromSeconds(6),
                MaxUncertainGapFrames: 0,
                CooldownDuration: TimeSpan.FromSeconds(30)),

            ProtectionIntensity.Strict => new ProtectionPolicy(
                ProtectionIntensity.Strict,
                AdultConfidenceThreshold: 0.72d,
                RequiredConsecutiveFrames: 2,
                MinimumSustainedDuration: TimeSpan.FromMilliseconds(350),
                MaxUncertainGapFrames: 0,
                CooldownDuration: TimeSpan.FromSeconds(15)),

            _ => new ProtectionPolicy(
                ProtectionIntensity.Balanced,
                AdultConfidenceThreshold: 0.80d,
                RequiredConsecutiveFrames: 3,
                MinimumSustainedDuration: TimeSpan.FromMilliseconds(1_600),
                MaxUncertainGapFrames: 0,
                CooldownDuration: TimeSpan.FromSeconds(20))
        };
}

public sealed record ProtectionDecision(
    ProtectionAction Action,
    DecisionReason Reason,
    int ConsecutiveAdultFrames,
    int RequiredConsecutiveFrames,
    double AverageAdultConfidence,
    TimeSpan SustainedDuration,
    int ProcessId,
    long FrameSequence,
    DateTimeOffset DecidedAtUtc,
    string Summary);

/// <summary>
/// Thread-safe, deterministic multi-frame consensus engine for local adult-content
/// classifications. Never emits CloseApplication on a single frame or on Uncertain
/// observations, and enforces per-target cooldown to prevent duplicate actions.
/// </summary>
public sealed class ProtectionDecisionEngine
{
    private static readonly TimeSpan MaximumGapBetweenFrames = TimeSpan.FromSeconds(10);

    private readonly object _sync = new();

    private ProtectionPolicy _policy;
    private string? _activeTargetKey;
    private int _consecutiveAdultFrames;
    private double _adultConfidenceSum;
    private long _lastProcessedFrameSequence;
    private DateTimeOffset _streakStartedAtUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastObservationAtUtc = DateTimeOffset.MinValue;
    private int _uncertainGapCount;
    private string? _lastActionedTargetKey;
    private DateTimeOffset _cooldownUntilUtc = DateTimeOffset.MinValue;

    public ProtectionDecisionEngine(ProtectionIntensity intensity = ProtectionIntensity.Balanced)
    {
        _policy = ProtectionPolicy.ForIntensity(intensity);
    }

    public ProtectionPolicy CurrentPolicy
    {
        get
        {
            lock (_sync)
            {
                return _policy;
            }
        }
    }

    public void SetIntensity(ProtectionIntensity intensity)
    {
        lock (_sync)
        {
            var nextPolicy = ProtectionPolicy.ForIntensity(intensity);
            if (_policy.Intensity == nextPolicy.Intensity)
                return;

            _policy = nextPolicy;
            ResetStreakLocked();
        }
    }

    /// <summary>
    /// Clears the active streak and frame sequence cursor (for example when a capture
    /// session restarts or focus changes) while preserving any active target cooldown.
    /// </summary>
    public void ResetTarget()
    {
        lock (_sync)
        {
            _activeTargetKey = null;
            _lastProcessedFrameSequence = 0;
            ResetStreakLocked();
        }
    }

    public void ResetAll()
    {
        lock (_sync)
        {
            _activeTargetKey = null;
            _lastProcessedFrameSequence = 0;
            _lastActionedTargetKey = null;
            _cooldownUntilUtc = DateTimeOffset.MinValue;
            ResetStreakLocked();
        }
    }

    public void MarkActionExecuted(
        long windowHandle,
        int processId,
        string executablePath,
        DateTimeOffset executedAtUtc)
    {
        if (!TryBuildTargetKey(windowHandle, processId, executablePath, out var targetKey))
            return;

        lock (_sync)
        {
            _lastActionedTargetKey = targetKey;
            _cooldownUntilUtc = executedAtUtc + _policy.CooldownDuration;
            ResetStreakLocked();
        }
    }

    public ProtectionDecision Evaluate(
        long windowHandle,
        string? executablePath,
        ContentClassificationResult? result)
    {
        lock (_sync)
        {
            if (result is null ||
                result.ProcessId <= 0 ||
                result.FrameSequence <= 0 ||
                !TryBuildTargetKey(windowHandle, result.ProcessId, executablePath, out var targetKey))
            {
                ResetStreakLocked();
                return CreateDecision(
                    ProtectionAction.Continue,
                    DecisionReason.InvalidObservation,
                    0,
                    0,
                    TimeSpan.Zero,
                    result?.ProcessId ?? 0,
                    result?.FrameSequence ?? 0,
                    result?.EvaluatedAtUtc ?? DateTimeOffset.UtcNow,
                    "Observation ignored due to invalid target or frame metadata.");
            }

            if (!IsValidProbability(result.Confidence) ||
                !IsValidProbability(result.AdultProbability) ||
                !IsValidProbability(result.NonAdultProbability))
            {
                ResetStreakLocked();
                return CreateDecision(
                    ProtectionAction.Continue,
                    DecisionReason.InvalidObservation,
                    0,
                    0,
                    TimeSpan.Zero,
                    result.ProcessId,
                    result.FrameSequence,
                    result.EvaluatedAtUtc,
                    "Observation ignored due to invalid probability values.");
            }

            var now = result.EvaluatedAtUtc;

            if (!string.Equals(_activeTargetKey, targetKey, StringComparison.Ordinal))
            {
                _activeTargetKey = targetKey;
                _lastProcessedFrameSequence = 0;
                ResetStreakLocked();
            }

            if (result.FrameSequence <= _lastProcessedFrameSequence)
            {
                return CreateDecision(
                    ProtectionAction.Continue,
                    DecisionReason.InvalidObservation,
                    _consecutiveAdultFrames,
                    GetAverageConfidenceLocked(),
                    GetSustainedDurationLocked(now),
                    result.ProcessId,
                    result.FrameSequence,
                    now,
                    "Duplicate or out-of-order frame observation ignored.");
            }

            _lastProcessedFrameSequence = result.FrameSequence;

            if (_lastActionedTargetKey is not null && now >= _cooldownUntilUtc)
            {
                _lastActionedTargetKey = null;
                _cooldownUntilUtc = DateTimeOffset.MinValue;
            }

            if (string.Equals(_lastActionedTargetKey, targetKey, StringComparison.Ordinal) &&
                now < _cooldownUntilUtc)
            {
                ResetStreakLocked();
                var remainingSeconds = Math.Max(1, (int)Math.Ceiling((_cooldownUntilUtc - now).TotalSeconds));
                return CreateDecision(
                    ProtectionAction.Continue,
                    DecisionReason.AlreadyActionedForTarget,
                    0,
                    0,
                    TimeSpan.Zero,
                    result.ProcessId,
                    result.FrameSequence,
                    now,
                    $"Decision already issued for this target; cooldown active ({remainingSeconds}s remaining).");
            }

            if (result.Label == ContentClassificationLabel.NonAdult)
            {
                ResetStreakLocked();
                return CreateDecision(
                    ProtectionAction.Continue,
                    DecisionReason.NonAdultContent,
                    0,
                    0,
                    TimeSpan.Zero,
                    result.ProcessId,
                    result.FrameSequence,
                    now,
                    "Non-adult frame observed; confirmation streak reset.");
            }

            if (result.Label == ContentClassificationLabel.Uncertain)
            {
                _uncertainGapCount++;
                if (_uncertainGapCount > _policy.MaxUncertainGapFrames)
                    ResetStreakLocked();

                return CreateDecision(
                    ProtectionAction.Continue,
                    DecisionReason.UncertainObservation,
                    _consecutiveAdultFrames,
                    GetAverageConfidenceLocked(),
                    GetSustainedDurationLocked(now),
                    result.ProcessId,
                    result.FrameSequence,
                    now,
                    $"Uncertain observation ({result.AbstentionReason}); no blocking decision issued.");
            }

            // Label is Adult: enforce both class probability and reported confidence threshold.
            if (result.AdultProbability < _policy.AdultConfidenceThreshold ||
                result.Confidence < _policy.AdultConfidenceThreshold)
            {
                ResetStreakLocked();
                return CreateDecision(
                    ProtectionAction.Continue,
                    DecisionReason.BelowConfidenceThreshold,
                    0,
                    0,
                    TimeSpan.Zero,
                    result.ProcessId,
                    result.FrameSequence,
                    now,
                    $"Adult probability ({result.AdultProbability:F2}) is below threshold ({_policy.AdultConfidenceThreshold:F2}).");
            }

            if (_lastObservationAtUtc != DateTimeOffset.MinValue &&
                (now < _lastObservationAtUtc || now - _lastObservationAtUtc > MaximumGapBetweenFrames))
            {
                ResetStreakLocked();
            }

            if (_consecutiveAdultFrames == 0)
                _streakStartedAtUtc = now;

            _consecutiveAdultFrames++;
            _adultConfidenceSum += result.AdultProbability;
            _lastObservationAtUtc = now;
            _uncertainGapCount = 0;

            var averageConfidence = GetAverageConfidenceLocked();
            var sustainedDuration = GetSustainedDurationLocked(now);

            if (_consecutiveAdultFrames < _policy.RequiredConsecutiveFrames ||
                sustainedDuration < _policy.MinimumSustainedDuration)
            {
                return CreateDecision(
                    ProtectionAction.Monitor,
                    DecisionReason.InsufficientConsecutiveFrames,
                    _consecutiveAdultFrames,
                    averageConfidence,
                    sustainedDuration,
                    result.ProcessId,
                    result.FrameSequence,
                    now,
                    $"Monitoring consecutive adult observations ({_consecutiveAdultFrames}/{_policy.RequiredConsecutiveFrames}, avg {averageConfidence:F2}).");
            }

            var confirmedFrames = _consecutiveAdultFrames;
            _lastActionedTargetKey = targetKey;
            _cooldownUntilUtc = now + _policy.CooldownDuration;
            ResetStreakLocked();

            return CreateDecision(
                ProtectionAction.CloseApplication,
                DecisionReason.ConfirmedAdultContent,
                confirmedFrames,
                averageConfidence,
                sustainedDuration,
                result.ProcessId,
                result.FrameSequence,
                now,
                $"Confirmed adult content across {confirmedFrames} consecutive frames (avg {averageConfidence:F2}, {_policy.Intensity}).");
        }
    }

    private ProtectionDecision CreateDecision(
        ProtectionAction action,
        DecisionReason reason,
        int consecutiveFrames,
        double averageConfidence,
        TimeSpan sustainedDuration,
        int processId,
        long frameSequence,
        DateTimeOffset decidedAtUtc,
        string summary)
    {
        return new ProtectionDecision(
            action,
            reason,
            consecutiveFrames,
            _policy.RequiredConsecutiveFrames,
            averageConfidence,
            sustainedDuration,
            processId,
            frameSequence,
            decidedAtUtc,
            summary);
    }

    private void ResetStreakLocked()
    {
        _consecutiveAdultFrames = 0;
        _adultConfidenceSum = 0;
        _streakStartedAtUtc = DateTimeOffset.MinValue;
        _lastObservationAtUtc = DateTimeOffset.MinValue;
        _uncertainGapCount = 0;
    }

    private double GetAverageConfidenceLocked() =>
        _consecutiveAdultFrames <= 0 ? 0d : _adultConfidenceSum / _consecutiveAdultFrames;

    private TimeSpan GetSustainedDurationLocked(DateTimeOffset now)
    {
        if (_streakStartedAtUtc == DateTimeOffset.MinValue || now <= _streakStartedAtUtc)
            return TimeSpan.Zero;

        return now - _streakStartedAtUtc;
    }

    private static bool IsValidProbability(double value) =>
        double.IsFinite(value) && value >= 0d && value <= 1d;

    private static bool TryBuildTargetKey(
        long windowHandle,
        int processId,
        string? executablePath,
        out string targetKey)
    {
        targetKey = string.Empty;
        if (windowHandle == 0 || processId <= 0 || string.IsNullOrWhiteSpace(executablePath))
            return false;

        try
        {
            var normalizedPath = Path.GetFullPath(executablePath).ToUpperInvariant();
            targetKey = $"{windowHandle}|{processId}|{normalizedPath}";
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }
}