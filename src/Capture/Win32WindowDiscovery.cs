using System.Runtime.InteropServices;

namespace Aegis.Capture;

/// <summary>
/// Minimal read-only window descriptor.
/// Privacy invariant: deliberately stores NO window title, class name, URL, or screenshot data.
/// </summary>
public sealed record DiscoveredWindow(
    IntPtr Handle,
    int ProcessId,
    bool IsVisible,
    bool IsMinimized);

public interface IWindowDiscovery
{
    IReadOnlyList<DiscoveredWindow> EnumerateWindowsForProcess(int processId);
}

/// <summary>
/// Windows-gated read-only window enumerator using user32.dll (EnumWindows, IsWindowVisible, IsIconic, GetWindowThreadProcessId).
/// Returns handles and PIDs only — never reads or stores window titles.
/// Cleanly returns an empty list on non-Windows platforms.
/// </summary>
public sealed class Win32WindowDiscovery : IWindowDiscovery
{
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public IReadOnlyList<DiscoveredWindow> EnumerateWindowsForProcess(int processId)
    {
        if (processId <= 0 || !OperatingSystem.IsWindows())
            return Array.Empty<DiscoveredWindow>();

        var results = new List<DiscoveredWindow>();
        var targetPid = (uint)processId;

        EnumWindows((hWnd, _) =>
        {
            GetWindowThreadProcessId(hWnd, out var pid);
            if (pid == targetPid)
            {
                results.Add(new DiscoveredWindow(
                    Handle: hWnd,
                    ProcessId: processId,
                    IsVisible: IsWindowVisible(hWnd),
                    IsMinimized: IsIconic(hWnd)));
            }
            return true;
        }, IntPtr.Zero);

        return results;
    }
}
