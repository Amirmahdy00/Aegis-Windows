using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using Aegis.Core;

namespace Aegis.ActivityAgent;

internal static class Program
{
    private const uint EventSystemForeground = 0x0003;
    private const uint WineventOutOfContext = 0x0000;
    private const uint WineventSkipOwnProcess = 0x0002;
    private const uint WmTimer = 0x0113;
    private const uint ActiveTimerIntervalMilliseconds = 1000;
    private const uint IdleTimerIntervalMilliseconds = 10_000;
    private const uint IdleThresholdMilliseconds = 60_000;
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(10);

    private static WinEventDelegate? _eventCallback;
    private static IntPtr _eventHook;
    private static UIntPtr _timerId = UIntPtr.Zero;
    private static uint _currentTimerInterval;
    private static bool _browserActive;
    private static int _activeBrowserProcessId;
    private static string? _activeBrowserPath;
    private static DateTimeOffset _lastSentUtc = DateTimeOffset.MinValue;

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
        {
            Trace.WriteLine("Aegis Activity Agent could not register the foreground-window event hook.");
            return;
        }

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
            SetBrowserActive(false, 0, null);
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
            SetBrowserActive(false, 0, null);
            DisableTimer();
            return;
        }

        _ = GetWindowThreadProcessId(foregroundWindow, out var processId);
        if (processId == 0)
        {
            SetBrowserActive(false, 0, null);
            DisableTimer();
            return;
        }

        try
        {
            using var process = Process.GetProcessById(checked((int)processId));
            var executablePath = process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(executablePath) ||
                !BrowserCatalog.IsBrowserProcess(executablePath))
            {
                SetBrowserActive(false, 0, null);
                DisableTimer();
                return;
            }

            var idleMilliseconds = GetIdleMilliseconds();
            var isRecentlyUsed = idleMilliseconds <= IdleThresholdMilliseconds;
            EnableTimer(isRecentlyUsed
                ? ActiveTimerIntervalMilliseconds
                : IdleTimerIntervalMilliseconds);
            SetBrowserActive(
                isRecentlyUsed,
                isRecentlyUsed ? process.Id : 0,
                isRecentlyUsed ? executablePath : null);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
                                   System.ComponentModel.Win32Exception or
                                   UnauthorizedAccessException or OverflowException)
        {
            SetBrowserActive(false, 0, null);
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

    private static void SetBrowserActive(bool active, int browserProcessId, string? executablePath)
    {
        var stateChanged =
            _browserActive != active ||
            _activeBrowserProcessId != browserProcessId ||
            !string.Equals(_activeBrowserPath, executablePath, StringComparison.OrdinalIgnoreCase);

        var now = DateTimeOffset.UtcNow;
        var heartbeatDue = active && now - _lastSentUtc >= HeartbeatInterval;

        if (!stateChanged && !heartbeatDue)
            return;

        _browserActive = active;
        _activeBrowserProcessId = browserProcessId;
        _activeBrowserPath = executablePath;
        _lastSentUtc = now;

        SendBrowserActivity(new BrowserActivityMessage(active, browserProcessId, executablePath));
    }

    private static void SendBrowserActivity(BrowserActivityMessage message)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(
                ".",
                ServiceProtocol.PipeName,
                PipeDirection.InOut,
                PipeOptions.None);

            pipe.Connect(750);
            pipe.ReadTimeout = 1000;
            pipe.WriteTimeout = 1000;

            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            using var reader = new StreamReader(pipe);

            var command = ServiceProtocol.BrowserActivityCommand + " " +
                          JsonSerializer.Serialize(message);
            writer.WriteLine(command);

            var response = reader.ReadLine();
            if (string.IsNullOrWhiteSpace(response))
                Trace.WriteLine("Aegis Service returned no response to browser activity state.");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or
                                   UnauthorizedAccessException or InvalidOperationException)
        {
            Trace.WriteLine($"Aegis browser activity IPC is unavailable: {ex.Message}");
        }
    }

    private static void EnableTimer(uint intervalMilliseconds)
    {
        if (_timerId != UIntPtr.Zero && _currentTimerInterval == intervalMilliseconds)
            return;

        if (_timerId != UIntPtr.Zero)
        {
            KillTimer(IntPtr.Zero, _timerId);
            _timerId = UIntPtr.Zero;
        }

        _timerId = SetTimer(IntPtr.Zero, UIntPtr.Zero, intervalMilliseconds, IntPtr.Zero);
        if (_timerId == UIntPtr.Zero)
        {
            _currentTimerInterval = 0;
            Trace.WriteLine("Aegis Activity Agent could not create its idle timer.");
            return;
        }

        _currentTimerInterval = intervalMilliseconds;
    }

    private static void DisableTimer()
    {
        if (_timerId == UIntPtr.Zero)
            return;

        KillTimer(IntPtr.Zero, _timerId);
        _timerId = UIntPtr.Zero;
        _currentTimerInterval = 0;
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
