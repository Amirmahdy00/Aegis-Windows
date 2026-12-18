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
    private const uint WmCaptureStopRequested = 0x8002;
    private const uint ActiveCheckIntervalMilliseconds = 1_000;
    private const uint IdleCheckIntervalMilliseconds = 10_000;
    private const uint UserIdleThresholdMilliseconds = 60_000;
    private const int CaptureFrameStallTimeoutSeconds = 20;
    private const int CaptureRecoveryInitialDelaySeconds = 15;
    private const int CaptureRecoveryMaximumDelaySeconds = 240;
    private const int CaptureRecoveryMaximumBackoffSteps = 5;

    private static WinEventDelegate? _eventCallback;
    private static IntPtr _eventHook;
    private static UIntPtr _timerId = UIntPtr.Zero;
    private static uint _currentTimerInterval;
    private static uint _mainThreadId;
    private static FileSystemWatcher? _settingsWatcher;
    private static string[] _selectedApplications = Array.Empty<string>();
    private static volatile bool _protectionEnabled;
    private static bool _applicationActive;
    private static int _activeProcessId;
    private static string? _activeExecutablePath;
    private static IntPtr _activeWindowHandle;
    private static int _captureIntervalMilliseconds = 1_000;
    private static DateTimeOffset _captureRetryAfterUtc;
    private static WindowCaptureSession? _captureSession;
    private static int _captureFrameReportedProcessId;
    private static int _captureFrameQualityReportedProcessId;
    private static int _captureRecoveryFailureCount;
    private static readonly List<CaptureBlock> PermanentlyBlockedCaptureTargets = new();
    private static int _captureGenerationCounter;
    private static int _activeCaptureGeneration;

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

                if (message.Message == WmCaptureStopRequested)
                {
                    var requestedGeneration = unchecked((int)message.WParam.ToUInt64());
                    if (requestedGeneration == 0 || requestedGeneration != _activeCaptureGeneration)
                        continue;

                    var stopDisposition = (CaptureStopDisposition)message.LParam.ToInt32();
                    var stoppedWindow = _activeWindowHandle;
                    var stoppedProcessId = _activeProcessId;
                    var stoppedExecutablePath = _activeExecutablePath;
                    var stoppedInterval = _captureIntervalMilliseconds;

                    StopWindowCapture();

                    if (stopDisposition == CaptureStopDisposition.RetryableFailure)
                    {
                        ScheduleCaptureRecovery("runtime capture failure");
                    }
                    else if (stopDisposition == CaptureStopDisposition.PermanentFailure &&
                             !string.IsNullOrWhiteSpace(stoppedExecutablePath))
                    {
                        BlockCaptureTarget(
                            stoppedWindow,
                            stoppedProcessId,
                            stoppedExecutablePath,
                            stoppedInterval,
                            "permanent capture failure");
                    }
                    continue;
                }

                TranslateMessage(in message);
                DispatchMessage(in message);
            }
        }
        finally
        {
            SetApplicationActive(false, 0, null);
            StopWindowCapture();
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
            Volatile.Write(
                ref _selectedApplications,
                settings.ProtectedApplicationPaths.ToArray());
            _protectionEnabled = settings.ProtectionEnabled;
            _captureIntervalMilliseconds = settings.Intensity switch
            {
                ProtectionIntensity.Light => 2_500,
                ProtectionIntensity.Balanced => 1_000,
                ProtectionIntensity.Strict => 500,
                _ => 1_000
            };
            PermanentlyBlockedCaptureTargets.Clear();

            Trace.WriteLine(
                $"Aegis Activity Agent loaded {Volatile.Read(ref _selectedApplications).Length} selected application(s).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   JsonException or ArgumentException or SecurityException)
        {
            // Invalid or unreadable settings must never broaden protection to other apps.
            Volatile.Write(ref _selectedApplications, Array.Empty<string>());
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
        var selectedApplications = Volatile.Read(ref _selectedApplications);
        if (!_protectionEnabled || selectedApplications.Length == 0)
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
                !SelectedApplicationMatcher.IsSelected(executablePath, selectedApplications))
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
                isRecentlyUsed ? Path.GetFullPath(executablePath) : null,
                isRecentlyUsed ? foregroundWindow : IntPtr.Zero);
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

    private static void SetApplicationActive(
        bool active,
        int processId,
        string? executablePath,
        IntPtr windowHandle = default)
    {
        var changed =
            _applicationActive != active ||
            _activeProcessId != processId ||
            _activeWindowHandle != windowHandle ||
            !string.Equals(
                _activeExecutablePath,
                executablePath,
                StringComparison.OrdinalIgnoreCase);

        if (changed)
        {
            _applicationActive = active;
            _activeProcessId = processId;
            _activeWindowHandle = windowHandle;
            _activeExecutablePath = executablePath;

            if (active)
            {
                Trace.WriteLine(
                    $"Aegis selected application became active: {executablePath} (PID {processId}, HWND {windowHandle}).");
            }
            else
            {
                Trace.WriteLine("Aegis selected application is no longer active; window capture is suspended.");
            }
        }

        if (!active || string.IsNullOrWhiteSpace(executablePath) || windowHandle == IntPtr.Zero)
        {
            StopWindowCapture();
            return;
        }

        EnsureWindowCapture(windowHandle, processId, executablePath);
    }

    private static void EnsureWindowCapture(IntPtr windowHandle, int processId, string executablePath)
    {
        if (_captureSession is not null &&
            _captureSession.IsFor(
                windowHandle,
                processId,
                executablePath,
                _captureIntervalMilliseconds))
        {
            if (!_captureSession.IsFrameStreamStalled(
                    TimeSpan.FromSeconds(CaptureFrameStallTimeoutSeconds)))
            {
                return;
            }

            Trace.WriteLine(
                $"Aegis detected a stalled capture frame stream for PID {processId}; the capture session will be recreated after a cooldown.");
            StopWindowCapture();
            ScheduleCaptureRecovery("capture frame stream stalled");
            return;
        }

        StopWindowCapture();

        if (IsCaptureTargetPermanentlyBlocked(
                windowHandle, processId, executablePath, _captureIntervalMilliseconds))
        {
            return;
        }

        if (DateTimeOffset.UtcNow < _captureRetryAfterUtc)
            return;

        var generation = Interlocked.Increment(ref _captureGenerationCounter);
        _activeCaptureGeneration = generation;
        WindowCaptureSession? capture = null;
        try
        {
            capture = new WindowCaptureSession(
                windowHandle,
                processId,
                executablePath,
                TimeSpan.FromMilliseconds(_captureIntervalMilliseconds),
                IsCaptureStillAuthorized,
                stopDisposition => PostThreadMessage(
                    _mainThreadId,
                    WmCaptureStopRequested,
                    new UIntPtr(unchecked((uint)generation)),
                    new IntPtr((int)stopDisposition)));

            capture.FrameCaptured += OnCapturedWindowFrame;
            capture.Start();
            _captureSession = capture;
            capture = null;
            _captureRetryAfterUtc = DateTimeOffset.MinValue;
        }
        catch (Exception ex) when (
            ex is not OutOfMemoryException and not AccessViolationException)
        {
            if (capture is not null)
            {
                capture.FrameCaptured -= OnCapturedWindowFrame;
                capture.Dispose();
            }

            if (_activeCaptureGeneration == generation)
                _activeCaptureGeneration = 0;

            if (WindowCaptureSession.IsRetryableFailure(ex))
            {
                ScheduleCaptureRecovery($"capture session start failed: {ex.Message}");
            }
            else
            {
                BlockCaptureTarget(
                    windowHandle,
                    processId,
                    executablePath,
                    _captureIntervalMilliseconds,
                    $"non-retryable capture session failure: {ex.GetType().Name}");
            }
        }
    }

    private static bool IsCaptureTargetPermanentlyBlocked(
        IntPtr windowHandle,
        int processId,
        string executablePath,
        int intervalMilliseconds)
    {
        return PermanentlyBlockedCaptureTargets.Any(block =>
            block.WindowHandle == windowHandle &&
            block.ProcessId == processId &&
            block.IntervalMilliseconds == intervalMilliseconds &&
            string.Equals(
                block.ExecutablePath,
                executablePath,
                StringComparison.OrdinalIgnoreCase));
    }

    private static void BlockCaptureTarget(
        IntPtr windowHandle,
        int processId,
        string executablePath,
        int intervalMilliseconds,
        string reason)
    {
        if (IsCaptureTargetPermanentlyBlocked(
                windowHandle, processId, executablePath, intervalMilliseconds))
        {
            return;
        }

        const int MaximumBlockedTargets = 32;
        if (PermanentlyBlockedCaptureTargets.Count >= MaximumBlockedTargets)
            PermanentlyBlockedCaptureTargets.RemoveAt(0);

        PermanentlyBlockedCaptureTargets.Add(new CaptureBlock(
            windowHandle,
            processId,
            Path.GetFullPath(executablePath),
            intervalMilliseconds));

        _captureRetryAfterUtc = DateTimeOffset.MinValue;
        Trace.WriteLine(
            $"Aegis disabled capture retries for HWND {windowHandle}, PID {processId}, until the target or settings change ({reason}).");
    }

    private sealed record CaptureBlock(
        IntPtr WindowHandle,
        int ProcessId,
        string ExecutablePath,
        int IntervalMilliseconds);

    private static void ScheduleCaptureRecovery(string reason)
    {
        var failureCount = Interlocked.Increment(ref _captureRecoveryFailureCount);
        var backoffStep = Math.Min(failureCount - 1, CaptureRecoveryMaximumBackoffSteps - 1);
        var delaySeconds = Math.Min(
            CaptureRecoveryInitialDelaySeconds * (1 << backoffStep),
            CaptureRecoveryMaximumDelaySeconds);

        _captureRetryAfterUtc = DateTimeOffset.UtcNow.AddSeconds(delaySeconds);
        Trace.WriteLine(
            $"Aegis scheduled capture recovery in {delaySeconds} seconds after {reason} (consecutive recovery failure {failureCount}).");
    }

    private static void StopWindowCapture()
    {
        var capture = _captureSession;
        _captureSession = null;
        _captureFrameReportedProcessId = 0;
        _captureFrameQualityReportedProcessId = 0;
        _activeCaptureGeneration = 0;

        if (capture is null)
            return;

        capture.FrameCaptured -= OnCapturedWindowFrame;
        capture.Dispose();
    }

    private static void OnCapturedWindowFrame(CapturedWindowFrame frame)
    {
        // A successfully delivered frame proves the recreated device/session is live.
        Interlocked.Exchange(ref _captureRecoveryFailureCount, 0);

        if (Interlocked.CompareExchange(
                ref _captureFrameReportedProcessId,
                frame.ProcessId,
                0) == 0)
        {
            Trace.WriteLine(
                $"Aegis captured the selected foreground window into transient memory: " +
                $"{frame.Width}x{frame.Height}, BGRA8, PID {frame.ProcessId}.");
        }

        if (frame.IsLikelyBlankOrProtected &&
            Interlocked.CompareExchange(
                ref _captureFrameQualityReportedProcessId,
                frame.ProcessId,
                0) == 0)
        {
            Trace.WriteLine(
                $"Aegis capture quality warning for PID {frame.ProcessId}: sampled frame is near-black and may be blank/protected. This hint is advisory and must be treated as Uncertain, never as a blocking decision.");
        }

        // Stage 3 will pass this transient frame directly to the local image classifier.
        // The frame buffer is cleared and returned to the pool immediately after this callback.
    }

    private static bool IsCaptureStillAuthorized(IntPtr windowHandle, int processId, string executablePath)
    {
        if (!_protectionEnabled ||
            GetForegroundWindow() != windowHandle ||
            !IsWindow(windowHandle) ||
            IsIconic(windowHandle) ||
            GetIdleMilliseconds() > UserIdleThresholdMilliseconds)
        {
            return false;
        }

        var selectedApplications = Volatile.Read(ref _selectedApplications);
        if (!SelectedApplicationMatcher.IsSelected(executablePath, selectedApplications))
            return false;

        _ = GetWindowThreadProcessId(windowHandle, out var currentProcessId);
        if (currentProcessId != (uint)processId)
            return false;

        try
        {
            var currentPath = GetProcessImagePath(processId);
            return string.Equals(
                Path.GetFullPath(currentPath),
                Path.GetFullPath(executablePath),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidOperationException or
            System.ComponentModel.Win32Exception or UnauthorizedAccessException or
            SecurityException or IOException)
        {
            return false;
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
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr windowHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr windowHandle);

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
