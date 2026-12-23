using Aegis.SharedContracts;

namespace Aegis.PolicyService;

/// <summary>
/// Stage B optional control-plane request types.
/// Strictly least-privilege: policy-state reads, validated updates, and health reporting ONLY.
/// Deliberately contains NO privileged process-kill interface, NO capture control, and NO service installer logic.
/// </summary>
public sealed record AuthenticatedCaller(
    string Sid,
    bool IsLocalAdmin,
    bool IsSameUserSession);

public sealed record PolicyStateSnapshot(
    int SchemaVersion,
    IReadOnlyList<TargetPolicy> Targets,
    IReadOnlyList<ScheduleWindow> Windows,
    DateTimeOffset UpdatedAtUtc);

public sealed record PolicyControlResult(
    bool Accepted,
    string ReasonCode,
    PolicyStateSnapshot? Snapshot = null);

/// <summary>
/// Contract for an optional future Stage B Windows service IPC boundary.
/// No Windows service is installed in this repository phase.
/// </summary>
public interface IPolicyControlPlane
{
    PolicyControlResult GetPolicyState(AuthenticatedCaller caller);
    PolicyControlResult UpdatePolicyState(AuthenticatedCaller caller, PolicyStateSnapshot proposedState);
    HealthState GetHealthStatus(AuthenticatedCaller caller);
}

/// <summary>
/// Reference ACL/authorization guard enforcing caller identity validation before control-plane operations.
/// Realistic Windows limit: a local Administrator sits outside the software tamper boundary.
/// </summary>
public sealed class PolicyControlAuthorization
{
    public static bool CanRead(AuthenticatedCaller? caller)
    {
        if (caller is null || string.IsNullOrWhiteSpace(caller.Sid))
            return false;
        return caller.IsSameUserSession || caller.IsLocalAdmin;
    }

    public static bool CanWrite(AuthenticatedCaller? caller)
    {
        if (caller is null || string.IsNullOrWhiteSpace(caller.Sid))
            return false;
        // Stage B write operations require elevated admin identity; standard users are read-only.
        return caller.IsLocalAdmin;
    }
}
