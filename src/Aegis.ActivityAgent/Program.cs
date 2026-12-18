using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.Json;
using Aegis.Core;
using Microsoft.Win32.SafeHandles;

namespace Aegis.ActivityAgent;

internal static class Program
{
    private const uint EventSystemForeground = 0x0003;
    private const uint WineventOutOfContext = 0x0000;
    private const uint WineventSkipOwnProcess = 0x0002;
    private const uint WmTimer = 0x0113;
    private const uint WmSettingsChanged = 0x8001;
    private const uint ActiveCheckIntervalMilliseconds = 1_000;
    private const uint IdleCheckIntervalMilliseconds = 10_000;
    private const uint UserIdleThresholdMilliseconds = 60_000;

    private static WinEventDelegate? _eventCallback;
    private static IntPtr _eventHook;
    private static UIntPtr _timerId = UIntPtr.Zero;
    private static uint _currentTimerInterval;
    private static uint _mainThreadId;
    private static FileSystemWatcher? _settingsWatcher;
    private static HashSet<string> _selectedApplications = new(StringComparer.OrdinalIgnoreCase);
    private static bool _protectionEnabled;
    private static bool _applicationActive;
    private static int _activeProcessId;
    private static string? _activeExecutablePath;

    [STAThread]
    private static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows())
            return 1;

        if (args.Any(argument =>
                string.Equals(argument, "--self-test", StringComparison.OrdinalIgnoreCase)))
        {
            return RunSelfTest();
        }

        _mainThreadId = GetCurrentThreadId();
        ReloadSettings();

        Directory.CreateDirectory(AegisSettingsStore.SettingsDirectory);
        _settingsWatcher = new FileSystemWatcher(
            AegisSettingsStore.SettingsDirectory,
            Path.GetFileName(AegisSettingsStore.SettingsPath))
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            EnableRaisingEvents = true
        };
        _settingsWatcher.Changed += OnSettingsFileChanged;
        _settingsWatcher.Created += OnSettingsFileChanged;
        _settingsWatcher.Renamed += OnSettingsFileRenamed;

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
            _settingsWatcher.Dispose();
            return 2;
        }

        try
        {
            EvaluateForegroundApplication();

            while (true)
            {
                var messageResult = GetMessage(out var message, IntPtr.Zero, 0, 0);
                if (messageResult <= 0)
                    break;

                if (message.Message == WmTimer)
                {
                    EvaluateForegroundApplication();
                    continue;
                }

                if (message.Message == WmSettingsChanged)
                {
                    ReloadSettings();
                    EvaluateForegroundApplication();
                    continue;
                }

                TranslateMessage(in message);
                DispatchMessage(in message);
            }
        }
        finally
        {
            SetApplicationActive(false, 0, null);
            DisableTimer();
            UnhookWinEvent(_eventHook);
            _settingsWatcher.Dispose();
        }

        return 0;
    }

    private static int RunSelfTest()
    {
        try
        {
            var settings = AegisSettingsStore.Load();
            _ = AegisSettingsStore.Normalize(settings);
            Trace.WriteLine(
                $"Aegis Activity Agent self-test passed. Selected applications: {settings.ProtectedApplicationPaths.Length}.");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   JsonException or ArgumentException or SecurityException)
        {
            Trace.WriteLine($"Aegis Activity Agent self-test failed: {ex}");
            return 3;
        }
    }

    private static void ReloadSettings()
    {
        try
        {
            var settings = AegisSettingsStore.Load();
            _selectedApplications = new HashSet<string>(
                settings.ProtectedApplicationPaths,
                StringComparer.OrdinalIgnoreCase);
            _protectionEnabled = settings.ProtectionEnabled;

            Trace.WriteLine(
                $"Aegis Activity Agent loaded {_selectedApplications.Count} selected application(s).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   JsonException or ArgumentException or SecurityException)
        {
            // Invalid or unreadable settings must never broaden protection to other apps.
            _selectedApplications = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _protectionEnabled = false;
            Trace.WriteLine($"Aegis could not read local settings; protection is inactive: {ex.Message}");
        }
    }

    private static void OnSettingsFileChanged(object sender, FileSystemEventArgs e)
    {
        PostThreadMessage(_mainThreadId, WmSettingsChanged, UIntPtr.Zero, IntPtr.Zero);
    }

    private static void OnSettingsFileRenamed(object sender, RenamedEventArgs e)
    {
        PostThreadMessage(_mainThreadId, WmSettingsChanged, UIntPtr.Zero, IntPtr.Zero);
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
        EvaluateForegroundApplication();
    }

    private static void EvaluateForegroundApplication()
    {
        if (!_protectionEnabled || _selectedApplications.Count == 0)
        {
            SetApplicationActive(false, 0, null);
            DisableTimer();
            return;
        }

        var foregroundWindow = GetForegroundWindow();
        if (foregroundWindow == IntPtr.Zero)
        {
            SetApplicationActive(false, 0, null);
            DisableTimer();
            return;
        }

        _ = GetWindowThreadProcessId(foregroundWindow, out var processId);
        if (processId == 0)
        {
            SetApplicationActive(false, 0, null);
            DisableTimer();
            return;
        }

        try
        {
            using var process = Process.GetProcessById(checked((int)processId));
            var executablePath = GetProcessImagePath(process.Id);

            if (string.IsNullOrWhiteSpace(executablePath) ||
                !SelectedApplicationMatcher.IsSelected(executablePath, _selectedApplications))
            {
                SetApplicationActive(false, 0, null);
                DisableTimer();
                return;
            }

            var idleMilliseconds = GetIdleMilliseconds();
            var isRecentlyUsed = idleMilliseconds <= UserIdleThresholdMilliseconds;

            EnableTimer(isRecentlyUsed
                ? ActiveCheckIntervalMilliseconds
                : IdleCheckIntervalMilliseconds);

            SetApplicationActive(
                isRecentlyUsed,
                isRecentlyUsed ? process.Id : 0,
                isRecentlyUsed ? Path.GetFullPath(executablePath) : null);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
                                   System.ComponentModel.Win32Exception or UnauthorizedAccessException or
                                   SecurityException or OverflowException or IOException)
        {
            SetApplicationActive(false, 0, null);
            DisableTimer();
            Trace.WriteLine($"Aegis could not resolve the foreground application: {ex.Message}");
        }
    }

    private static void SetApplicationActive(bool active, int processId, string? executablePath)
    {
        var changed =
            _applicationActive != active ||
            _activeProcessId != processId ||
            !string.Equals(
                _activeExecutablePath,
                executablePath,
                StringComparison.OrdinalIgnoreCase);

        if (!changed)
            return;

        _applicationActive = active;
        _activeProcessId = processId;
        _activeExecutablePath = executablePath;

        if (active)
        {
            Trace.WriteLine(
                $"Aegis selected application became active: {executablePath} (PID {processId}).");
            // The future capture/classification pipeline will start from this transition.
        }
        else
        {
            Trace.WriteLine("Aegis selected application is no longer active; capture work is suspended.");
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

    private static void EnableTimer(uint intervalMilliseconds)
    {
        if (_timerId != UIntPtr.Zero && _currentTimerInterval == intervalMilliseconds)
            return;

        DisableTimer();

        _timerId = SetTimer(IntPtr.Zero, UIntPtr.Zero, intervalMilliseconds, IntPtr.Zero);
        if (_timerId == UIntPtr.Zero)
        {
            _currentTimerInterval = 0;
            Trace.WriteLine("Aegis Activity Agent could not create its foreground activity timer.");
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

    private static string GetProcessImagePath(int processId)
    {
        const uint ProcessQueryLimitedInformation = 0x1000;
        using var processHandle = OpenProcess(
            ProcessQueryLimitedInformation,
            inheritHandle: false,
            unchecked((uint)processId));

        if (processHandle.IsInvalid)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        var path = new StringBuilder(32768);
        uint pathLength = (uint)path.Capacity;
        if (!QueryFullProcessImageName(processHandle, 0, path, ref pathLength))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        return path.ToString();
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

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PostThreadMessage(
        uint threadId, uint message, UIntPtr wParam, IntPtr lParam);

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
