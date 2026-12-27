namespace Aegis.SharedContracts;

/// <summary>
/// Strong process-instance identity used for all discovery, inference binding, and enforcement checks.
/// Never perform enforcement using PID alone.
/// </summary>
public sealed record ProcessInstanceId(
    int ProcessId,
    DateTimeOffset CreationTimeUtc,
    string NormalizedPath,
    string? SignerThumbprint = null)
{
    public bool Matches(ProcessInstanceId other, bool requireSignerMatch)
    {
        if (ProcessId != other.ProcessId) return false;
        if (CreationTimeUtc != other.CreationTimeUtc) return false;
        if (!string.Equals(NormalizedPath, other.NormalizedPath, StringComparison.OrdinalIgnoreCase))
            return false;

        if (requireSignerMatch)
        {
            if (string.IsNullOrWhiteSpace(SignerThumbprint) || string.IsNullOrWhiteSpace(other.SignerThumbprint))
                return false;
            return string.Equals(SignerThumbprint, other.SignerThumbprint, StringComparison.OrdinalIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(SignerThumbprint) && !string.IsNullOrWhiteSpace(other.SignerThumbprint))
        {
            return string.Equals(SignerThumbprint, other.SignerThumbprint, StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }
}

/// <summary>
/// Explicitly user-selected target policy. Lookalike names without matching normalized path (and optional signer) are rejected.
/// </summary>
public sealed record TargetPolicy(
    string PolicyId,
    string DisplayLabel,
    string NormalizedExecutablePath,
    string? RequiredSignerThumbprint = null,
    bool Enabled = true,
    bool AllowSingleProcessTermination = false);

/// <summary>
/// Local wall-clock schedule window using start-inclusive, end-exclusive [Start, End) semantics.
/// Supports overnight wrap-around when Start &gt; End and optional inclusive [StartDate, EndDate] bounds.
/// </summary>
public sealed record ScheduleWindow(
    string WindowId,
    TimeOnly StartLocal,
    TimeOnly EndLocal,
    IReadOnlySet<DayOfWeek> DaysOfWeek,
    string TimeZoneId,
    bool Enabled = true,
    DateOnly? StartDate = null,
    DateOnly? EndDate = null);

/// <summary>
/// In-memory frame metadata only. Deliberately contains NO disk path, thumbnail, URL, or window title.
/// </summary>
public sealed record FrameMetadata(
    Guid FrameId,
    long SequenceNumber,
    ProcessInstanceId InstanceId,
    DateTimeOffset CapturedAtUtc,
    int Width,
    int Height,
    CaptureSurfaceState SurfaceState);

public enum CaptureSurfaceState
{
    Inspectable = 0,
    NotInspectableMinimized = 1,
    NotInspectableOccluded = 2,
    NotInspectableProtected = 3,
    NotInspectableUnavailable = 4
}

public enum ClassifierStatus
{
    Ok = 0,
    ModelUnavailable = 1,
    Error = 2
}

/// <summary>
/// Numeric classification output only — no raw pixels, thumbnails, or embeddings.
/// </summary>
public sealed record InferenceScore(
    Guid FrameId,
    ProcessInstanceId InstanceId,
    DateTimeOffset CapturedAtUtc,
    DateTimeOffset ScoredAtUtc,
    double ConfidenceScore,
    ClassifierStatus Status,
    string? OpaqueErrorCode = null);

public enum EnforcementAction
{
    None = 0,
    RequestGracefulClose = 1,
    TerminateSingleProcess = 2
}

public sealed record EnforcementDecision(
    EnforcementAction Action,
    ProcessInstanceId? TargetInstance,
    string ReasonCode,
    DateTimeOffset DecidedAtUtc,
    bool FailClosed = false);

public enum AuditEventType
{
    ScheduleEnter = 0,
    ScheduleExit = 1,
    ClockJumpDetected = 2,
    DstAdjustment = 3,
    TargetRejected = 4,
    CaptureNotInspectable = 5,
    QueueDroppedOldest = 6,
    ModelUnavailable = 7,
    DecisionTriggered = 8,
    DecisionSuppressedFailClosed = 9,
    ProcessActionAttempted = 10,
    ProcessActionRejectedIdentity = 11,
    ProcessActionCompleted = 12,
    HealthStateChanged = 13
}

/// <summary>
/// Strictly metadata-only audit event.
/// Contains NO frames, window titles, URLs, thumbnails, or embeddings.
/// </summary>
public sealed record AuditEvent(
    Guid EventId,
    DateTimeOffset TimestampUtc,
    AuditEventType EventType,
    string ReasonCode,
    string? PolicyId = null,
    int? ProcessId = null,
    string? ConfidenceBucket = null,
    string? OpaqueErrorCode = null);

public enum ComponentHealth
{
    Healthy = 0,
    DegradedFailClosed = 1,
    Stopped = 2
}

public sealed record HealthState(
    ComponentHealth Overall,
    bool ScheduleActive,
    bool ModelReady,
    bool CaptureInspectable,
    long DroppedQueueFrames,
    string StatusCode,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Shared canonical normalization for executable paths across policy matching, storage, and GUI.
/// </summary>
public static class PathNormalizer
{
    public static string NormalizeExecutablePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        var trimmed = path.Trim();
        try
        {
            if (OperatingSystem.IsWindows() && Path.IsPathRooted(trimmed))
            {
                trimmed = Path.GetFullPath(trimmed);
            }
        }
        catch
        {
            // Fall back to canonical slash/casing normalization when path cannot be resolved.
        }

        return trimmed.Replace('/', '\\').TrimEnd('\\').ToUpperInvariant();
    }
}
