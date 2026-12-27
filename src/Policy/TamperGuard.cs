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
    UninstallApplication = 5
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
    string ReasonCode = "cooldown_pending");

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
        string? targetId = null)
    {
        var appliesAt = nowUtc + _config.EffectiveCooldown;
        var pending = new PendingPolicyChange(
            ChangeId: Guid.NewGuid(),
            Action: action,
            RequestedAtUtc: nowUtc,
            AppliesAtUtc: appliesAt,
            TargetId: string.IsNullOrWhiteSpace(targetId) ? null : targetId.Trim(),
            ReasonCode: "cooldown_pending");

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
    /// (removes/disables an existing window, shrinks active days, or narrows [Start, End) duration).
    /// </summary>
    public static bool IsScheduleLoosening(
        IReadOnlyList<ScheduleWindow> currentWindows,
        IReadOnlyList<ScheduleWindow> proposedWindows)
    {
        ArgumentNullException.ThrowIfNull(currentWindows);
        ArgumentNullException.ThrowIfNull(proposedWindows);

        var proposedById = proposedWindows.ToDictionary(w => w.WindowId, StringComparer.OrdinalIgnoreCase);

        foreach (var current in currentWindows.Where(w => w.Enabled))
        {
            if (!proposedById.TryGetValue(current.WindowId, out var proposed) || !proposed.Enabled)
                return true;

            if (!string.Equals(current.TimeZoneId, proposed.TimeZoneId, StringComparison.OrdinalIgnoreCase))
                return true;

            foreach (var day in current.DaysOfWeek)
            {
                if (!proposed.DaysOfWeek.Contains(day))
                    return true;
            }

            if (proposed.StartLocal != current.StartLocal || proposed.EndLocal != current.EndLocal)
            {
                var currentDuration = ComputeWindowDuration(current.StartLocal, current.EndLocal);
                var proposedDuration = ComputeWindowDuration(proposed.StartLocal, proposed.EndLocal);
                if (proposedDuration < currentDuration ||
                    proposed.StartLocal > current.StartLocal ||
                    proposed.EndLocal < current.EndLocal)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static TimeSpan ComputeWindowDuration(TimeOnly start, TimeOnly end)
    {
        if (start == end)
            return TimeSpan.Zero;

        return end > start
            ? end - start
            : (TimeSpan.FromHours(24) - start.ToTimeSpan()) + end.ToTimeSpan();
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
