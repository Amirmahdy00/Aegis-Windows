using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Aegis.SharedContracts;

namespace Aegis.PolicyService;

public sealed record PolicyIpcRequest(
    string Command,
    PolicyStateSnapshot? ProposedState = null);

public sealed record PolicyIpcResponse(
    bool Accepted,
    string ReasonCode,
    PolicyStateSnapshot? Snapshot = null,
    HealthState? Health = null);

/// <summary>
/// Authorization-enforcing dispatcher for Stage B policy-state IPC requests.
/// Strictly limited to get_policy_state, update_policy_state, and get_health_status.
/// Deliberately exposes NO privileged process-kill or capture commands.
/// </summary>
public sealed class PolicyControlDispatcher
{
    private readonly IPolicyControlPlane _controlPlane;

    public PolicyControlDispatcher(IPolicyControlPlane controlPlane)
    {
        ArgumentNullException.ThrowIfNull(controlPlane);
        _controlPlane = controlPlane;
    }

    public PolicyIpcResponse Dispatch(AuthenticatedCaller? caller, PolicyIpcRequest? request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Command))
            return new PolicyIpcResponse(false, "invalid_request");

        return request.Command.Trim().ToLowerInvariant() switch
        {
            "get_policy_state" => HandleGetState(caller),
            "update_policy_state" => HandleUpdateState(caller, request.ProposedState),
            "get_health_status" => HandleGetHealth(caller),
            _ => new PolicyIpcResponse(false, "unknown_or_disallowed_command")
        };
    }

    private PolicyIpcResponse HandleGetState(AuthenticatedCaller? caller)
    {
        if (!PolicyControlAuthorization.CanRead(caller))
            return new PolicyIpcResponse(false, "unauthorized_read");

        var result = _controlPlane.GetPolicyState(caller!);
        return new PolicyIpcResponse(result.Accepted, result.ReasonCode, result.Snapshot);
    }

    private PolicyIpcResponse HandleUpdateState(AuthenticatedCaller? caller, PolicyStateSnapshot? proposed)
    {
        if (!PolicyControlAuthorization.CanWrite(caller))
            return new PolicyIpcResponse(false, "unauthorized_write_requires_admin");
        if (proposed is null)
            return new PolicyIpcResponse(false, "missing_proposed_state");

        var result = _controlPlane.UpdatePolicyState(caller!, proposed);
        return new PolicyIpcResponse(result.Accepted, result.ReasonCode, result.Snapshot);
    }

    private PolicyIpcResponse HandleGetHealth(AuthenticatedCaller? caller)
    {
        if (!PolicyControlAuthorization.CanRead(caller))
            return new PolicyIpcResponse(false, "unauthorized_read");

        var health = _controlPlane.GetHealthStatus(caller!);
        return new PolicyIpcResponse(true, "ok", Health: health);
    }
}

/// <summary>
/// Minimal Stage B named-pipe policy-state server scaffold.
/// NOT auto-installed and NOT auto-started as a Windows service.
/// </summary>
public sealed class NamedPipePolicyServer
{
    private readonly string _pipeName;
    private readonly PolicyControlDispatcher _dispatcher;

    public NamedPipePolicyServer(string pipeName, PolicyControlDispatcher dispatcher)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
            throw new ArgumentException("Pipe name is required.", nameof(pipeName));
        ArgumentNullException.ThrowIfNull(dispatcher);

        _pipeName = pipeName;
        _dispatcher = dispatcher;
    }

    public async Task ServeSingleConnectionAsync(AuthenticatedCaller caller, CancellationToken cancellationToken)
    {
        await using var server = new NamedPipeServerStream(
            _pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);

        await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

        using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
        await using var writer = new StreamWriter(server, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };

        var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        PolicyIpcRequest? request = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(line))
                request = JsonSerializer.Deserialize<PolicyIpcRequest>(line);
        }
        catch (JsonException)
        {
            request = null;
        }

        var response = _dispatcher.Dispatch(caller, request);
        var responseJson = JsonSerializer.Serialize(response);
        await writer.WriteLineAsync(responseJson).ConfigureAwait(false);
    }
}
