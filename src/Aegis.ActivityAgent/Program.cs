using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Aegis.ActivityAgent;

internal static class Program
{
    private const uint EventSystemForeground = 0x0003;
    private const uint WineventOutOfContext = 0x0000;
    private const uint WineventSkipOwnProcess = 0x0002;
    private const uint WmTimer = 0x0113;
    private const uint TimerIntervalMilliseconds = 1000;
    private const uint IdleThresholdMilliseconds = 60_000;

    private static readonly HashSet<string> BrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "opera_gx",
        "vivaldi", "browser", "waterfox", "librewolf", "chromium",
        "thorium", "arc", "zen", "floorp"
    };

    private static WinEventDelegate? _eventCallback;
    private static IntPtr _eventHook;
    private static UIntPtr _timerId = UIntPtr.Zero;
    private static bool _browserActive;
    private static string? _activeBrowserPath;

    [STAThread]
    private static void Main()
    {
        if (!OperatingSystem.IsWindows())
            return;

        _eventCallback = OnForegroundChanged;
        _eventHook = SetWinEventHook(
            EventSystemForeground,
            EventSystemForeground,
            IntPtr.Zero,
            _eventCallback,
            0,
            0,
            WineventOutOfContext | WineventSkipOwnProcess);

        if (_eventHook == IntPtr.Zero)
            return;

        try
        {
            EvaluateForegroundBrowser();
            while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                if (message.Message == WmTimer)
                {
                    EvaluateForegroundBrowser();
                    continue;
                }

                TranslateMessage(in message);
                DispatchMessage(in message);
            }
        }
        finally
        {
            SetBrowserActive(false, null);
            DisableTimer();
            UnhookWinEvent(_eventHook);
        }
    }

    private static void OnForegroundChanged(
        IntPtr hook,
        uint eventType,
        IntPtr windowHandle,
        int objectId,
        int childId,
        uint eventThread,
        uint eventTime)
    {
        EvaluateForegroundBrowser();
    }

    private static void EvaluateForegroundBrowser()
    {
        var foregroundWindow = GetForegroundWindow();
        if (foregroundWindow == IntPtr.Zero)
        {
            SetBrowserActive(false, null);
            DisableTimer();
            return;
        }

        _ = GetWindowThreadProcessId(foregroundWindow, out var processId);
        if (processId == 0)
        {
            SetBrowserActive(false, null);
            DisableTimer();
            return;
        }

        try
        {
            using var process = Process.GetProcessById(checked((int)processId));
            if (!BrowserProcessNames.Contains(process.ProcessName))
            {
                SetBrowserActive(false, null);
                DisableTimer();
                return;
            }

            var executablePath = process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                SetBrowserActive(false, null);
                DisableTimer();
                return;
            }

            EnableTimer();
            var idleMilliseconds = GetIdleMilliseconds();
            var isRecentlyUsed = idleMilliseconds <= IdleThresholdMilliseconds;
            SetBrowserActive(isRecentlyUsed, isRecentlyUsed ? executablePath : null);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
                                   System.ComponentModel.Win32Exception or
                                   UnauthorizedAccessException)
        {
            SetBrowserActive(false, null);
            DisableTimer();
        }
    }

    private static uint GetIdleMilliseconds()
    {
        var input = new LastInputInfo
        {
            Size = (uint)Marshal.SizeOf<LastInputInfo>()
        };

        if (!GetLastInputInfo(ref input))
            return uint.MaxValue;

        return unchecked((uint)Environment.TickCount - input.Time);
    }

    private static void SetBrowserActive(bool active, string? executablePath)
    {
        if (_browserActive == active &&
            string.Equals(_activeBrowserPath, executablePath, StringComparison.OrdinalIgnoreCase))
            return;

        _browserActive = active;
        _activeBrowserPath = executablePath;

        // This prototype intentionally reports state locally only. Authenticated
        // service IPC is added in the next milestone; no browsing history is collected.
        Trace.WriteLine(active
            ? $"Browser activity active: {executablePath}"
            : "Browser activity inactive.");
    }

    private static void EnableTimer()
    {
        if (_timerId != UIntPtr.Zero)
            return;

        _timerId = SetTimer(IntPtr.Zero, UIntPtr.Zero, TimerIntervalMilliseconds, IntPtr.Zero);
    }

    private static void DisableTimer()
    {
        if (_timerId == UIntPtr.Zero)
            return;

        KillTimer(IntPtr.Zero, _timerId);
        _timerId = UIntPtr.Zero;
    }

    private delegate void WinEventDelegate(
        IntPtr hook, uint eventType, IntPtr windowHandle,
        int objectId, int childId, uint eventThread, uint eventTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public IntPtr WindowHandle;
        public uint Message;
        public UIntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr eventHookModule,
        WinEventDelegate callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr eventHook);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetLastInputInfo(ref LastInputInfo lastInputInfo);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern UIntPtr SetTimer(
        IntPtr window, UIntPtr timerId, uint interval, IntPtr timerCallback);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr window, UIntPtr timerId);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out NativeMessage message, IntPtr window, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(in NativeMessage message);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(in NativeMessage message);
}
