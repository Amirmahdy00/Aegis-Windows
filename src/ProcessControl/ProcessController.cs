using Aegis.SharedContracts;

namespace Aegis.ProcessControl;

public sealed record ProcessActionResult(
    bool Executed,
    EnforcementAction Action,
    string ReasonCode);

public interface IProcessInspector
{
    ProcessInstanceId? InspectLiveInstance(int processId);
    bool RequestGracefulClose(int processId);
    bool TerminateSingleProcess(int processId);
}

public interface IProcessController
{
    ProcessActionResult Execute(
        ProcessInstanceId expectedInstance,
        EnforcementAction action,
        bool requireSignerMatch,
        bool allowSingleProcessTermination);
}

/// <summary>
/// Revalidates live process handle identity (PID + CreationTimeUtc + NormalizedPath + optional SignerThumbprint)
/// immediately before any action. Never acts on PID alone and never performs recursive process-tree kill.
/// </summary>
public sealed class ProcessController : IProcessController
{
    private readonly IProcessInspector _inspector;

    public ProcessController(IProcessInspector inspector)
    {
        ArgumentNullException.ThrowIfNull(inspector);
        _inspector = inspector;
    }

    public ProcessActionResult Execute(
        ProcessInstanceId expectedInstance,
        EnforcementAction action,
        bool requireSignerMatch,
        bool allowSingleProcessTermination)
    {
        ArgumentNullException.ThrowIfNull(expectedInstance);

        if (action == EnforcementAction.None)
            return new ProcessActionResult(false, action, "no_action_requested");

        var live = _inspector.InspectLiveInstance(expectedInstance.ProcessId);
        if (live is null)
            return new ProcessActionResult(false, action, "process_not_found");

        if (!expectedInstance.Matches(live, requireSignerMatch))
            return new ProcessActionResult(false, action, "identity_revalidation_failed");

        if (action == EnforcementAction.RequestGracefulClose)
        {
            var closed = _inspector.RequestGracefulClose(live.ProcessId);
            return new ProcessActionResult(closed, action, closed ? "graceful_close_requested" : "graceful_close_failed");
        }

        if (action == EnforcementAction.TerminateSingleProcess)
        {
            if (!allowSingleProcessTermination)
                return new ProcessActionResult(false, action, "single_process_termination_disabled");

            // Explicitly single-process only; recursive process-tree kill is prohibited by design.
            var terminated = _inspector.TerminateSingleProcess(live.ProcessId);
            return new ProcessActionResult(terminated, action, terminated ? "single_process_terminated" : "termination_failed");
        }

        return new ProcessActionResult(false, action, "unsupported_action");
    }
}
