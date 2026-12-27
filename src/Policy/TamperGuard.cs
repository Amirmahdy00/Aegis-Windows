using System.Text.Json;
using Aegis.SharedContracts;

namespace Aegis.Policy;

public enum TamperSensitiveAction
{
    PauseMonitoring = 0,
    ExitApplication = 1,
    RemoveTarget = 2,
    LoosenSchedule = 3,
    DisableProtection = 4,
    UninstallApplication = 5,
    ModifySettings = 6
}

public sealed record TamperGuardConfig(
    bool LockDuringActiveWindow = true,
    TimeSpan? CooldownPeriod = null,
    bool RequireOutsideActiveWindowToApply = true)
{
    public static readonly TimeSpan DefaultCooldown = TimeSpan.FromHours(24);

    public TimeSpan EffectiveCooldown =>
        CooldownPeriod is { } cd && cd > TimeSpan.Zero ? cd : DefaultCooldown;
}

/// <summary>
/// Persisted metadata-only pending change request.
/// Contains NO raw frames, window titles, URLs, thumbnails, or embeddings.
/// </summary>
public sealed record PendingPolicyChange(
    Guid ChangeId,
    TamperSensitiveAction Action,
    DateTimeOffset RequestedAtUtc,
    DateTimeOffset AppliesAtUtc,
    string? TargetId = null,
    string ReasonCode = "cooldown_pending",
    string? PayloadJson = null);

public sealed record TamperGuardState(
    int SchemaVersion,
    List<PendingPolicyChange> PendingChanges,
    DateTimeOffset UpdatedAtUtc)
{
    public static TamperGuardState CreateEmpty(DateTimeOffset nowUtc) =>
        new(1, new List<PendingPolicyChange>(), nowUtc);
}

public sealed record TamperGuardResult(
    bool Allowed,
    string ReasonCode,
    string? ActiveWindowId = null,
    PendingPolicyChange? PendingChange = null,
    TimeSpan? RemainingCooldown = null);

/// <summary>
/// In-app Time-Lock &amp; Cooldown Enforcement guard for the policy/controller layer.
/// During an active enforcement window, locks/rejects Pause, Exit/Quit, target removal,
/// schedule-loosening changes, and accidental uninstall attempts (fail closed).
/// Changes are queued as persisted cooldown requests with zero raw content stored.
///
/// NOTE: User-mode software controls provide self-accountability friction and are NOT
/// administrator-proof. A local Administrator, Safe Mode, or physical access can bypass them.
/// </summary>
public sealed class TamperGuard
{
    private readonly ScheduleEngine _scheduleEngine;
    private readonly TamperGuardConfig _config;
    private readonly List<PendingPolicyChange> _pendingChanges = new();
    private readonly object _gate = new();

    public TamperGuard(
        ScheduleEngine scheduleEngine,
        TamperGuardConfig? config = null,
        IEnumerable<PendingPolicyChange>? initialPendingChanges = null)
    {
        ArgumentNullException.ThrowIfNull(scheduleEngine);
        _scheduleEngine = scheduleEngine;
        _config = config ?? new TamperGuardConfig();

        if (initialPendingChanges is not null)
        {
            _pendingChanges.AddRange(initialPendingChanges);
        }
    }

    public TamperGuardConfig Config => _config;

    public IReadOnlyList<PendingPolicyChange> GetPendingChanges()
    {
        lock (_gate)
        {
            return _pendingChanges.ToArray();
        }
    }

    public TamperGuardState SnapshotState(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            return new TamperGuardState(1, _pendingChanges.ToList(), nowUtc);
        }
    }

    public TamperGuardResult EvaluateAction(TamperSensitiveAction action, DateTimeOffset nowUtc)
    {
        var eval = EvaluateScheduleFailClosed(nowUtc, out var failedClosed);
        if (failedClosed)
        {
            return new TamperGuardResult(
                Allowed: false,
                ReasonCode: "schedule_eval_error_fail_closed");
        }

        if (_config.LockDuringActiveWindow && eval.IsActive)
        {
            return new TamperGuardResult(
                Allowed: false,
                ReasonCode: GetLockedReasonCode(action),
                ActiveWindowId: eval.ActiveWindowId);
        }

        return new TamperGuardResult(
            Allowed: true,
            ReasonCode: "allowed_outside_active_window",
            ActiveWindowId: eval.ActiveWindowId);
    }

    public TamperGuardResult RequestDelayedChange(
        TamperSensitiveAction action,
        DateTimeOffset nowUtc,
        string? targetId = null,
        string? payloadJson = null)
    {
        var appliesAt = nowUtc + _config.EffectiveCooldown;
        var pending = new PendingPolicyChange(
            ChangeId: Guid.NewGuid(),
            Action: action,
            RequestedAtUtc: nowUtc,
            AppliesAtUtc: appliesAt,
            TargetId: string.IsNullOrWhiteSpace(targetId) ? null : targetId.Trim(),
            ReasonCode: "cooldown_pending",
            PayloadJson: string.IsNullOrWhiteSpace(payloadJson) ? null : payloadJson);

        lock (_gate)
        {
            _pendingChanges.Add(pending);
        }

        return new TamperGuardResult(
            Allowed: false,
            ReasonCode: "change_queued_cooldown_required",
            PendingChange: pending,
            RemainingCooldown: _config.EffectiveCooldown);
    }

    public TamperGuardResult TryApplyPendingChange(Guid changeId, DateTimeOffset nowUtc)
    {
        PendingPolicyChange? pending;
        lock (_gate)
        {
            pending = _pendingChanges.FirstOrDefault(p => p.ChangeId == changeId);
        }

        if (pending is null)
        {
            return new TamperGuardResult(false, "pending_change_not_found");
        }

        if (nowUtc < pending.AppliesAtUtc)
        {
            return new TamperGuardResult(
                Allowed: false,
                ReasonCode: "cooldown_not_elapsed",
                PendingChange: pending,
                RemainingCooldown: pending.AppliesAtUtc - nowUtc);
        }

        var eval = EvaluateScheduleFailClosed(nowUtc, out var failedClosed);
        if (failedClosed)
        {
            return new TamperGuardResult(false, "schedule_eval_error_fail_closed", PendingChange: pending);
        }

        if (_config.RequireOutsideActiveWindowToApply && _config.LockDuringActiveWindow && eval.IsActive)
        {
            return new TamperGuardResult(
                Allowed: false,
                ReasonCode: "cooldown_elapsed_waiting_for_inactive_window",
                ActiveWindowId: eval.ActiveWindowId,
                PendingChange: pending,
                RemainingCooldown: TimeSpan.Zero);
        }

        lock (_gate)
        {
            _pendingChanges.RemoveAll(p => p.ChangeId == changeId);
        }

        return new TamperGuardResult(
            Allowed: true,
            ReasonCode: "pending_change_applied",
            ActiveWindowId: eval.ActiveWindowId,
            PendingChange: pending,
            RemainingCooldown: TimeSpan.Zero);
    }

    public bool CancelPendingChange(Guid changeId)
    {
        lock (_gate)
        {
            return _pendingChanges.RemoveAll(p => p.ChangeId == changeId) > 0;
        }
    }

    public TamperGuardResult CheckUninstallAllowed(DateTimeOffset nowUtc) =>
        EvaluateAction(TamperSensitiveAction.UninstallApplication, nowUtc);

    /// <summary>
    /// Detects whether a proposed schedule change loosens enforcement compared to the current schedule
    /// by comparing combined minute-of-week coverage across all enabled windows (including overlapping
    /// windows, overnight wrap-around, timezones, and optional [StartDate, EndDate] bounds).
    /// </summary>
    public static bool IsScheduleLoosening(
        IReadOnlyList<ScheduleWindow> currentWindows,
        IReadOnlyList<ScheduleWindow> proposedWindows)
    {
        ArgumentNullException.ThrowIfNull(currentWindows);
        ArgumentNullException.ThrowIfNull(proposedWindows);

        const int MinutesPerDay = 24 * 60;
        const int MinutesPerWeek = 7 * MinutesPerDay;

        var currentEnabled = currentWindows.Where(w => w.Enabled && w.StartLocal != w.EndLocal && w.DaysOfWeek.Count > 0).ToList();
        if (currentEnabled.Count == 0)
            return false;

        var proposedEnabled = proposedWindows.Where(w => w.Enabled && w.StartLocal != w.EndLocal && w.DaysOfWeek.Count > 0).ToList();
        if (proposedEnabled.Count == 0)
            return true;

        var proposedByTz = proposedEnabled
            .GroupBy(w => string.IsNullOrWhiteSpace(w.TimeZoneId) ? "UTC" : w.TimeZoneId.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var currentGroup in currentEnabled
            .GroupBy(w => string.IsNullOrWhiteSpace(w.TimeZoneId) ? "UTC" : w.TimeZoneId.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            if (!proposedByTz.TryGetValue(currentGroup.Key, out var proposedInTz))
                return true;

            var proposedCoverage = new bool[MinutesPerWeek];
            var allProposedUnbounded = true;
            foreach (var p in proposedInTz)
            {
                if (p.StartDate is not null || p.EndDate is not null)
                    allProposedUnbounded = false;
                MarkWindowMinutes(p, proposedCoverage, MinutesPerDay, MinutesPerWeek);
            }

            // Fast path: check combined minute-of-week union when no proposed window has date bounds.
            if (allProposedUnbounded)
            {
                var currentCoverage = new bool[MinutesPerWeek];
                foreach (var c in currentGroup)
                    MarkWindowMinutes(c, currentCoverage, MinutesPerDay, MinutesPerWeek);

                for (var m = 0; m < MinutesPerWeek; m++)
                {
                    if (currentCoverage[m] && !proposedCoverage[m])
                        return true;
                }

                continue;
            }

            // Exact per-minute date-range check when one or more proposed windows have [StartDate, EndDate] bounds.
            foreach (var c in currentGroup)
            {
                var cStart = c.StartDate ?? DateOnly.MinValue;
                var cEnd = c.EndDate ?? DateOnly.MaxValue;
                if (cEnd < cStart)
                    continue;

                var cMinutes = new bool[MinutesPerWeek];
                MarkWindowMinutes(c, cMinutes, MinutesPerDay, MinutesPerWeek);

                var coveringRanges = new List<(DateOnly Start, DateOnly End)>();
                var proposedWithMinutes = proposedInTz.Select(p =>
                {
                    var pMinutes = new bool[MinutesPerWeek];
                    MarkWindowMinutes(p, pMinutes, MinutesPerDay, MinutesPerWeek);
                    return (Window: p, Minutes: pMinutes);
                }).ToList();

                for (var m = 0; m < MinutesPerWeek; m++)
                {
                    if (!cMinutes[m])
                        continue;

                    if (!proposedCoverage[m])
                        return true;

                    coveringRanges.Clear();
                    foreach (var pm in proposedWithMinutes)
                    {
                        if (!pm.Minutes[m])
                            continue;
                        var ps = pm.Window.StartDate ?? DateOnly.MinValue;
                        var pe = pm.Window.EndDate ?? DateOnly.MaxValue;
                        if (pe >= ps)
                            coveringRanges.Add((ps, pe));
                    }

                    if (!DateRangesCover(coveringRanges, cStart, cEnd))
                        return true;
                }
            }
        }

        return false;
    }

    private static void MarkWindowMinutes(ScheduleWindow window, bool[] target, int minutesPerDay, int minutesPerWeek)
    {
        var startMin = window.StartLocal.Hour * 60 + window.StartLocal.Minute;
        var endMin = window.EndLocal.Hour * 60 + window.EndLocal.Minute;
        var duration = endMin > startMin
            ? endMin - startMin
            : (minutesPerDay - startMin) + endMin;

        foreach (var day in window.DaysOfWeek)
        {
            var baseOffset = (int)day * minutesPerDay + startMin;
            for (var i = 0; i < duration; i++)
            {
                target[(baseOffset + i) % minutesPerWeek] = true;
            }
        }
    }

    private static bool DateRangesCover(List<(DateOnly Start, DateOnly End)> ranges, DateOnly targetStart, DateOnly targetEnd)
    {
        if (ranges.Count == 0)
            return false;

        ranges.Sort((a, b) => a.Start.CompareTo(b.Start));
        var coveredThrough = targetStart;
        var started = false;

        foreach (var (s, e) in ranges)
        {
            if (e < targetStart)
                continue;
            if (s > targetEnd)
                break;

            if (!started)
            {
                if (s > targetStart)
                    return false;
                coveredThrough = e;
                started = true;
            }
            else
            {
                if (s > coveredThrough && (coveredThrough == DateOnly.MaxValue || s > coveredThrough.AddDays(1)))
                    return false;
                if (e > coveredThrough)
                    coveredThrough = e;
            }

            if (coveredThrough >= targetEnd)
                return true;
        }

        return started && coveredThrough >= targetEnd;
    }

    private ScheduleEvaluation EvaluateScheduleFailClosed(DateTimeOffset nowUtc, out bool failedClosed)
    {
        try
        {
            failedClosed = false;
            return _scheduleEngine.Evaluate(nowUtc);
        }
        catch
        {
            failedClosed = true;
            return new ScheduleEvaluation(true, null, false, false, "schedule_eval_error_fail_closed");
        }
    }

    private static string GetLockedReasonCode(TamperSensitiveAction action) => action switch
    {
        TamperSensitiveAction.PauseMonitoring => "locked_active_window_pause",
        TamperSensitiveAction.ExitApplication => "locked_active_window_exit",
        TamperSensitiveAction.RemoveTarget => "locked_active_window_remove_target",
        TamperSensitiveAction.LoosenSchedule => "locked_active_window_loosen_schedule",
        TamperSensitiveAction.DisableProtection => "locked_active_window_disable_protection",
        TamperSensitiveAction.UninstallApplication => "locked_active_window_uninstall",
        TamperSensitiveAction.ModifySettings => "locked_active_window_modify_settings",
        _ => "locked_active_window"
    };
}

/// <summary>
/// Atomic JSON persistence store for TamperGuardState (pending cooldown requests only; zero raw content).
/// Fails closed if the state file is corrupted or unreadable.
/// </summary>
public sealed class TamperGuardStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;

    public TamperGuardStateStore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("State file path is required.", nameof(filePath));
        _filePath = filePath;
    }

    public string FilePath => _filePath;

    public (bool IsValid, TamperGuardState? State, string ReasonCode) Load()
    {
        if (!File.Exists(_filePath))
        {
            return (true, TamperGuardState.CreateEmpty(DateTimeOffset.UtcNow), "state_not_found_empty");
        }

        try
        {
            var json = File.ReadAllText(_filePath);
            if (string.IsNullOrWhiteSpace(json))
                return (false, null, "state_empty_fail_closed");

            var state = JsonSerializer.Deserialize<TamperGuardState>(json, JsonOptions);
            if (state is null)
                return (false, null, "state_null_fail_closed");

            return (true, state, "state_loaded");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return (false, null, "state_corrupt_fail_closed");
        }
    }

    public void Save(TamperGuardState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var tempPath = _filePath + ".tmp";
        var json = JsonSerializer.Serialize(state, JsonOptions);
        File.WriteAllText(tempPath, json, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, _filePath, overwrite: true);
    }
}
