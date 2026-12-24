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
    bool IsMinimized,
    int Width = 0,
    int Height = 0)
{
    public long Area => (long)Math.Max(0, Width) * Math.Max(0, Height);
}

public interface IWindowDiscovery
{
    IReadOnlyList<DiscoveredWindow> EnumerateWindowsForProcess(int processId);
}

/// <summary>
/// Windows-gated read-only window enumerator using user32.dll (EnumWindows, IsWindowVisible, IsIconic, GetWindowRect, GetWindowThreadProcessId).
/// Returns handles, PIDs, state, and dimensions only — never reads or stores window titles.
/// Cleanly returns an empty list on non-Windows platforms.
/// </summary>
public sealed class Win32WindowDiscovery : IWindowDiscovery
{
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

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
                var width = 0;
                var height = 0;
                if (GetWindowRect(hWnd, out var rect))
                {
                    width = Math.Max(0, rect.Right - rect.Left);
                    height = Math.Max(0, rect.Bottom - rect.Top);
                }

                results.Add(new DiscoveredWindow(
                    Handle: hWnd,
                    ProcessId: processId,
                    IsVisible: IsWindowVisible(hWnd),
                    IsMinimized: IsIconic(hWnd),
                    Width: width,
                    Height: height));
            }
            return true;
        }, IntPtr.Zero);

        return results;
    }
}
