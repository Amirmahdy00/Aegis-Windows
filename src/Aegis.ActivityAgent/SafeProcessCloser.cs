using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Aegis.Core;
using Microsoft.Win32.SafeHandles;

namespace Aegis.ActivityAgent;

internal readonly record struct CloseTargetResult(
    CloseOutcome Outcome,
    string ApplicationName,
    string Diagnostic);

/// <summary>
/// Safely closes a single confirmed application window. Re-validates protection state,
/// selected-application membership, HWND-to-PID ownership, full executable image path,
/// and kernel process creation time before graceful WM_CLOSE and before any controlled
/// TerminateProcess fallback.
/// </summary>
internal sealed class SafeProcessCloser
{
    private const uint WmClose = 0x0010;
    private const uint ProcessTerminate = 0x0001;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x0010_0000;
    private const uint WaitObject0 = 0x0000_0000;
    private const uint GracefulCloseTimeoutMilliseconds = 3_000;
    private const uint DestroyedWindowExitGraceMilliseconds = 500;
    private const uint ForceCloseWaitTimeoutMilliseconds = 2_000;

    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system",
        "registry",
        "smss.exe",
        "csrss.exe",
        "wininit.exe",
        "winlogon.exe",
        "services.exe",
        "lsass.exe",
        "svchost.exe",
        "dwm.exe",
        "explorer.exe",
        "sihost.exe",
        "fontdrvhost.exe",
        "taskmgr.exe",
        "aegis.activityagent.exe",
        "aegis.ui.exe"
    };

    private readonly object _inFlightLock = new();
    private readonly HashSet<int> _closingProcessIds = new();

    public CloseTargetResult CloseTarget(
        IntPtr windowHandle,
        int processId,
        string expectedExecutablePath,
        Func<bool> isProtectionEnabled,
        Func<IReadOnlyCollection<string>> getSelectedApplications)
    {
        var fallbackAppName = SafeFileName(expectedExecutablePath);

        if (windowHandle == IntPtr.Zero ||
            processId <= 4 ||
            processId == Environment.ProcessId ||
            string.IsNullOrWhiteSpace(expectedExecutablePath))
        {
            return new CloseTargetResult(
                CloseOutcome.SkippedIdentityMismatch,
                fallbackAppName,
                "Target handle, PID, or executable path was invalid.");
        }

        if (ProtectedProcessNames.Contains(fallbackAppName))
        {
            return new CloseTargetResult(
                CloseOutcome.SkippedSystemProcess,
                fallbackAppName,
                "Refused to close a protected system or Aegis process.");
        }

        if (!isProtectionEnabled())
        {
            return new CloseTargetResult(
                CloseOutcome.SkippedDisabled,
                fallbackAppName,
                "Protection was disabled before closing.");
        }

        string normalizedExpectedPath;
        try
        {
            normalizedExpectedPath = Path.GetFullPath(expectedExecutablePath);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return new CloseTargetResult(
                CloseOutcome.SkippedIdentityMismatch,
                fallbackAppName,
                "Expected executable path could not be normalized.");
        }

        if (!SelectedApplicationMatcher.IsSelected(normalizedExpectedPath, getSelectedApplications()))
        {
            return new CloseTargetResult(
                CloseOutcome.SkippedNotSelected,
                fallbackAppName,
                "Application is no longer in the selected list.");
        }

        lock (_inFlightLock)
        {
            if (!_closingProcessIds.Add(processId))
            {
                return new CloseTargetResult(
                    CloseOutcome.SkippedAlreadyClosing,
                    fallbackAppName,
                    "A close operation is already in progress for this process.");
            }
        }

        try
        {
            if (!IsWindow(windowHandle))
            {
                return new CloseTargetResult(
                    CloseOutcome.SkippedIdentityMismatch,
                    fallbackAppName,
                    "Target window no longer exists.");
            }

            _ = GetWindowThreadProcessId(windowHandle, out var windowProcessId);
            if (windowProcessId != unchecked((uint)processId))
            {
                return new CloseTargetResult(
                    CloseOutcome.SkippedIdentityMismatch,
                    fallbackAppName,
                    "Window handle no longer belongs to the confirmed PID.");
            }

            // Open with least privilege first; terminate access is only requested
            // if the graceful WM_CLOSE request does not exit the process in time.
            using var queryHandle = OpenProcess(
                ProcessQueryLimitedInformation | Synchronize,
                inheritHandle: false,
                unchecked((uint)processId));

            if (queryHandle.IsInvalid)
            {
                return new CloseTargetResult(
                    CloseOutcome.Failed,
                    fallbackAppName,
                    $"Could not open target process (Win32 error {Marshal.GetLastWin32Error()}).");
            }

            if (!TryGetProcessIdentity(queryHandle, out var actualImagePath, out var creationTime))
            {
                return new CloseTargetResult(
                    CloseOutcome.SkippedIdentityMismatch,
                    fallbackAppName,
                    "Could not verify process image path or creation time.");
            }

            var actualAppName = SafeFileName(actualImagePath);
            if (ProtectedProcessNames.Contains(actualAppName))
            {
                return new CloseTargetResult(
                    CloseOutcome.SkippedSystemProcess,
                    actualAppName,
                    "Actual process image is a protected system or Aegis process.");
            }

            if (!string.Equals(actualImagePath, normalizedExpectedPath, StringComparison.OrdinalIgnoreCase))
            {
                return new CloseTargetResult(
                    CloseOutcome.SkippedIdentityMismatch,
                    actualAppName,
                    "Process executable path did not match the confirmed target.");
            }

            if (!SelectedApplicationMatcher.IsSelected(actualImagePath, getSelectedApplications()))
            {
                return new CloseTargetResult(
                    CloseOutcome.SkippedNotSelected,
                    actualAppName,
                    "Actual process executable is not selected for protection.");
            }

            if (!isProtectionEnabled())
            {
                return new CloseTargetResult(
                    CloseOutcome.SkippedDisabled,
                    actualAppName,
                    "Protection was disabled before sending close request.");
            }

            // Re-verify window ownership immediately prior to WM_CLOSE.
            if (IsWindow(windowHandle))
            {
                _ = GetWindowThreadProcessId(windowHandle, out var recheckWindowPid);
                if (recheckWindowPid != unchecked((uint)processId))
                {
                    return new CloseTargetResult(
                        CloseOutcome.SkippedIdentityMismatch,
                        actualAppName,
                        "Window ownership changed immediately before WM_CLOSE.");
                }

                var posted = PostMessageW(windowHandle, WmClose, UIntPtr.Zero, IntPtr.Zero);
                var waitMs = posted
                    ? GracefulCloseTimeoutMilliseconds
                    : DestroyedWindowExitGraceMilliseconds;

                if (WaitForSingleObject(queryHandle, waitMs) == WaitObject0)
                {
                    return new CloseTargetResult(
                        CloseOutcome.ClosedGracefully,
                        actualAppName,
                        posted
                            ? "Application exited gracefully after WM_CLOSE."
                            : "Application exited cleanly.");
                }
            }
            else if (WaitForSingleObject(queryHandle, DestroyedWindowExitGraceMilliseconds) == WaitObject0)
            {
                return new CloseTargetResult(
                    CloseOutcome.ClosedGracefully,
                    actualAppName,
                    "Application exited after its window closed.");
            }

            // Graceful close timed out. Re-check authorization and exact process identity
            // (path + kernel creation time) before controlled TerminateProcess fallback.
            if (!isProtectionEnabled())
            {
                return new CloseTargetResult(
                    CloseOutcome.SkippedDisabled,
                    actualAppName,
                    "Protection was disabled during graceful close wait; force close aborted.");
            }

            if (!SelectedApplicationMatcher.IsSelected(actualImagePath, getSelectedApplications()))
            {
                return new CloseTargetResult(
                    CloseOutcome.SkippedNotSelected,
                    actualAppName,
                    "Application was deselected during graceful close wait; force close aborted.");
            }

            if (WaitForSingleObject(queryHandle, 0) == WaitObject0)
            {
                return new CloseTargetResult(
                    CloseOutcome.ClosedGracefully,
                    actualAppName,
                    "Application exited just before force-close escalation.");
            }

            using var terminateHandle = OpenProcess(
                ProcessTerminate | ProcessQueryLimitedInformation | Synchronize,
                inheritHandle: false,
                unchecked((uint)processId));

            if (terminateHandle.IsInvalid)
            {
                if (WaitForSingleObject(queryHandle, 0) == WaitObject0)
                {
                    return new CloseTargetResult(
                        CloseOutcome.ClosedGracefully,
                        actualAppName,
                        "Application exited before force-close handle was acquired.");
                }

                return new CloseTargetResult(
                    CloseOutcome.Failed,
                    actualAppName,
                    $"Could not acquire terminate handle (Win32 error {Marshal.GetLastWin32Error()}).");
            }

            if (!TryGetProcessIdentity(terminateHandle, out var terminateImagePath, out var terminateCreationTime) ||
                terminateCreationTime != creationTime ||
                !string.Equals(terminateImagePath, actualImagePath, StringComparison.OrdinalIgnoreCase))
            {
                return new CloseTargetResult(
                    CloseOutcome.SkippedIdentityMismatch,
                    actualAppName,
                    "Process identity changed before force close; aborted.");
            }

            if (!TerminateProcess(terminateHandle, exitCode: 1))
            {
                var error = Marshal.GetLastWin32Error();
                if (WaitForSingleObject(queryHandle, 0) == WaitObject0)
                {
                    return new CloseTargetResult(
                        CloseOutcome.ClosedGracefully,
                        actualAppName,
                        "Application exited concurrently.");
                }

                return new CloseTargetResult(
                    CloseOutcome.Failed,
                    actualAppName,
                    $"Controlled force close failed (Win32 error {error}).");
            }

            if (WaitForSingleObject(terminateHandle, ForceCloseWaitTimeoutMilliseconds) == WaitObject0)
            {
                return new CloseTargetResult(
                    CloseOutcome.ForceClosed,
                    actualAppName,
                    "Application did not respond to WM_CLOSE and was force closed safely.");
            }

            return new CloseTargetResult(
                CloseOutcome.Failed,
                actualAppName,
                "Process remained running after controlled force-close attempt.");
        }
        catch (Exception ex) when (
            ex is not OutOfMemoryException and not AccessViolationException)
        {
            Trace.WriteLine($"Aegis safe process closer error: {ex.GetType().Name}: {ex.Message}");
            return new CloseTargetResult(
                CloseOutcome.Failed,
                fallbackAppName,
                $"Unexpected close error: {ex.GetType().Name}.");
        }
        finally
        {
            lock (_inFlightLock)
            {
                _closingProcessIds.Remove(processId);
            }
        }
    }

    private static bool TryGetProcessIdentity(
        SafeProcessHandle processHandle,
        out string fullImagePath,
        out long creationTime)
    {
        fullImagePath = string.Empty;
        creationTime = 0;

        var pathBuilder = new StringBuilder(32768);
        var pathLength = (uint)pathBuilder.Capacity;
        if (!QueryFullProcessImageName(processHandle, 0, pathBuilder, ref pathLength))
            return false;

        if (!GetProcessTimes(processHandle, out creationTime, out _, out _, out _))
            return false;

        try
        {
            fullImagePath = Path.GetFullPath(pathBuilder.ToString());
            return fullImagePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    private static string SafeFileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "unknown";

        try
        {
            var fileName = Path.GetFileName(path.Trim());
            return string.IsNullOrWhiteSpace(fileName) ? "unknown" : fileName;
        }
        catch (ArgumentException)
        {
            return "unknown";
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(
        SafeProcessHandle process,
        uint flags,
        StringBuilder executablePath,
        ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(
        SafeProcessHandle process,
        out long creationTime,
        out long exitTime,
        out long kernelTime,
        out long userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr windowHandle);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr windowHandle, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(
        IntPtr windowHandle,
        uint message,
        UIntPtr wParam,
        IntPtr lParam);
}