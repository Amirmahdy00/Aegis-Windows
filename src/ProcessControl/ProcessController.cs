using System.ComponentModel;
using System.Diagnostics;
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
/// Live Windows process inspector enforcing strict single-process actions only.
/// Never performs recursive process-tree termination.
/// </summary>
public sealed class LiveProcessInspector : IProcessInspector
{
    public ProcessInstanceId? InspectLiveInstance(int processId)
    {
        if (processId <= 0)
            return null;

        try
        {
            using var proc = Process.GetProcessById(processId);
            if (proc.HasExited)
                return null;

            var startTimeUtc = proc.StartTime.ToUniversalTime();
            var path = proc.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(path))
                return null;

            var normalized = path.Trim().Replace('/', '\\').TrimEnd('\\').ToUpperInvariant();
            var signerThumbprint = RunningProcessEnumerator.TryReadSignerThumbprint(path);
            return new ProcessInstanceId(proc.Id, new DateTimeOffset(startTimeUtc, TimeSpan.Zero), normalized, signerThumbprint);
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    public bool RequestGracefulClose(int processId)
    {
        if (processId <= 0)
            return false;

        try
        {
            using var proc = Process.GetProcessById(processId);
            if (proc.HasExited)
                return false;

            return proc.CloseMainWindow();
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public bool TerminateSingleProcess(int processId)
    {
        if (processId <= 0)
            return false;

        try
        {
            using var proc = Process.GetProcessById(processId);
            if (proc.HasExited)
                return false;

            // Explicitly single-process only; recursive process-tree kill is prohibited by design.
            proc.Kill(entireProcessTree: false);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
    }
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
