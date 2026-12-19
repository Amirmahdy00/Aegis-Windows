using System.Collections.Concurrent;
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
    private const uint WmDisplayChange = 0x007E;
    private const uint WmTimer = 0x0113;
    private const uint WmPowerBroadcast = 0x0218;
    private const uint WmSettingsChanged = 0x8001;
    private const uint WmCaptureStopRequested = 0x8002;
    private const uint WmDisplayChanged = 0x8003;
    private const uint WmPowerStateChanged = 0x8004;
    private const uint WmCloseTargetRequested = 0x8005;
    private const uint WsPopup = 0x8000_0000;
    private const uint DeviceNotifyCallback = 2;
    private const uint PbtApmSuspend = 0x0004;
    private const uint PbtApmResumeSuspend = 0x0007;
    private const uint PbtApmResumeAutomatic = 0x0012;
    private const uint ActiveCheckIntervalAcMilliseconds = 1_000;
    private const uint ActiveCheckIntervalBatteryMilliseconds = 2_000;
    private const uint IdleCheckIntervalAcMilliseconds = 10_000;
    private const uint IdleCheckIntervalBatteryMilliseconds = 15_000;
    private const uint UserIdleThresholdMilliseconds = 60_000;
    private const int ErrorInsufficientBuffer = 122;
    private const int CaptureFrameStallTimeoutSeconds = 20;
    private const int CaptureRecoveryInitialDelaySeconds = 15;
    private const int DeviceLostInitialDelaySeconds = 4;
    private const int CaptureRecoveryMaximumDelaySeconds = 240;
    private const int CaptureRecoveryMaximumBackoffSteps = 5;
    private const int MaximumBatterySaverCaptureIntervalMilliseconds = 5_000;
    private const string NotificationWindowClassName = "AegisActivityAgentNotificationWindow";

    private static readonly TimeSpan StatusUpdateThrottleInterval = TimeSpan.FromSeconds(5);
    private static readonly object StatusWriteLock = new();
    private static readonly IntPtr DpiAwarenessContextPerMonitorAwareV2 = new(-4);
    private static readonly DiagnosticsCaptureFrameConsumer FrameConsumer = new();
    private static readonly OnnxContentClassifier ContentClassifier = new();
    private static readonly ProtectionDecisionEngine DecisionEngine = new();
    private static readonly SafeProcessCloser ProcessCloser = new();
    private static readonly ConcurrentQueue<PendingCloseRequest> PendingCloseRequests = new();
    private static readonly List<CaptureBlock> PermanentlyBlockedCaptureTargets = new();

    private static WinEventDelegate? _eventCallback;
    private static WndProcDelegate? _notificationWindowProc;
    private static DeviceNotifyCallbackRoutine? _powerCallback;
    private static IntPtr _eventHook;
    private static IntPtr _notificationWindowHandle;
    private static IntPtr _moduleHandle;
    private static bool _notificationClassRegistered;
    private static IntPtr _powerNotifyHandle;
    private static UIntPtr _timerId = UIntPtr.Zero;
    private static uint _currentTimerInterval;
    private static uint _mainThreadId;
    private static FileSystemWatcher? _settingsWatcher;
    private static string[] _selectedApplications = Array.Empty<string>();
    private static ProtectionIntensity _configuredIntensity = ProtectionIntensity.Balanced;
    private static volatile bool _protectionEnabled;
    private static volatile bool _systemSuspended;
    private static bool _applicationActive;
    private static int _activeProcessId;
    private static string? _activeExecutablePath;
    private static IntPtr _activeWindowHandle;
    private static IntPtr _lastRecoveryTargetWindow;
    private static int _lastRecoveryTargetProcessId;
    private static int _captureIntervalMilliseconds = 1_000;
    private static DateTimeOffset _captureRetryAfterUtc;
    private static WindowCaptureSession? _captureSession;
    private static int _captureRecoveryFailureCount;
    private static int _consecutiveDeviceLostCount;
    private static bool _preferWarpOnNextCapture;
    private static int _captureGenerationCounter;
    private static volatile int _activeCaptureGeneration;
    private static string _lastStatusSignature = string.Empty;
    private static DateTimeOffset _lastStatusWriteUtc = DateTimeOffset.MinValue;
    private static int _lastReportedAiEngineState = -1;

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

        TryEnablePerMonitorDpiAwareness();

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

        RegisterSystemNotifications();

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
            PublishCaptureStatus(
                CaptureHealthState.Unavailable,
                "Could not register foreground-window monitoring.",
                lastError: "SetWinEventHook failed",
                force: true);
            UnregisterSystemNotifications();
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

                if (message.WindowHandle == IntPtr.Zero && message.Message == WmSettingsChanged)
                {
                    ReloadSettings();
                    if (!_systemSuspended)
                        EvaluateForegroundApplication();
                    continue;
                }

                if (message.WindowHandle == IntPtr.Zero && message.Message == WmDisplayChanged)
                {
                    Trace.WriteLine("Aegis detected a display configuration change; refreshing window capture.");
                    ResetRecoveryState();
                    StopWindowCapture();
                    if (!_systemSuspended)
                        EvaluateForegroundApplication();
                    continue;
                }

                if (message.WindowHandle == IntPtr.Zero && message.Message == WmPowerStateChanged)
                {
                    var suspending = message.WParam.ToUInt64() != 0;
                    HandlePowerStateChange(suspending);
                    continue;
                }

                if (message.WindowHandle == IntPtr.Zero && message.Message == WmCloseTargetRequested)
                {
                    var activeGeneration = _activeCaptureGeneration;
                    PendingCloseRequest? matchedRequest = null;

                    while (PendingCloseRequests.TryDequeue(out var candidate))
                    {
                        if (activeGeneration != 0 && candidate.Generation == activeGeneration)
                            matchedRequest = candidate;
                    }

                    if (matchedRequest is not null)
                        ExecuteConfirmedClose(matchedRequest);

                    continue;
                }

                if (message.WindowHandle == IntPtr.Zero && message.Message == WmCaptureStopRequested)
                {
                    var requestedGeneration = unchecked((int)message.WParam.ToUInt64());
                    if (requestedGeneration == 0 || requestedGeneration != _activeCaptureGeneration)
                        continue;

                    var stopDisposition = (CaptureStopDisposition)message.LParam.ToInt32();
                    var activeSession = Volatile.Read(ref _captureSession);
                    var stoppedWindow = activeSession?.WindowHandle ?? _activeWindowHandle;
                    var stoppedProcessId = activeSession?.ProcessId ?? _activeProcessId;
                    var stoppedExecutablePath = activeSession?.ExecutablePath ?? _activeExecutablePath;
                    var stoppedInterval = activeSession?.MinimumFrameIntervalMilliseconds ?? _captureIntervalMilliseconds;

                    StopWindowCapture();

                    switch (stopDisposition)
                    {
                        case CaptureStopDisposition.DeviceLost:
                            HandleDeviceLostFailure(
                                stoppedWindow,
                                stoppedProcessId,
                                stoppedExecutablePath,
                                "runtime D3D11 device loss");
                            break;
                        case CaptureStopDisposition.MonitorChanged:
                            if (!_systemSuspended)
                                EvaluateForegroundApplication();
                            break;
                        case CaptureStopDisposition.RetryableFailure:
                            ScheduleCaptureRecovery(
                                stoppedWindow,
                                stoppedProcessId,
                                stoppedExecutablePath,
                                "runtime capture failure");
                            break;
                        case CaptureStopDisposition.PermanentFailure:
                            if (!string.IsNullOrWhiteSpace(stoppedExecutablePath))
                            {
                                BlockCaptureTarget(
                                    stoppedWindow,
                                    stoppedProcessId,
                                    stoppedExecutablePath,
                                    stoppedInterval,
                                    "permanent capture failure");
                            }
                            break;
                    }
                    continue;
                }

                TranslateMessage(in message);
                DispatchMessage(in message);
            }
        }
        finally
        {
            while (PendingCloseRequests.TryDequeue(out _))
            {
            }

            SetApplicationActive(false, 0, null);
            StopWindowCapture();
            DecisionEngine.ResetAll();
            ContentClassifier.Dispose();
            DisableTimer();
            UnhookWinEvent(_eventHook);
            UnregisterSystemNotifications();
            _settingsWatcher.Dispose();
            PublishCaptureStatus(
                CaptureHealthState.Inactive,
                "Activity Agent stopped.",
                force: true);
        }

        return 0;
    }

    private static void ExecuteConfirmedClose(PendingCloseRequest request)
    {
        if (!_protectionEnabled ||
            !SelectedApplicationMatcher.IsSelected(
                request.ExecutablePath,
                Volatile.Read(ref _selectedApplications)))
        {
            return;
        }

        StopWindowCapture();
        ContentClassifier.UnloadModel("Confirmed adult content action initiated.");

        PublishCaptureStatus(
            CaptureHealthState.Inactive,
            "Confirmed adult content detected; closing selected application.",
            executablePath: request.ExecutablePath,
            force: true);

        _ = Task.Run(() =>
        {
            var result = ProcessCloser.CloseTarget(
                request.WindowHandle,
                request.ProcessId,
                request.ExecutablePath,
                () => _protectionEnabled,
                () => Volatile.Read(ref _selectedApplications));

            DecisionEngine.MarkActionExecuted(
                request.WindowHandle.ToInt64(),
                request.ProcessId,
                request.ExecutablePath,
                DateTimeOffset.UtcNow);

            try
            {
                ProtectionActionLogStore.Append(new ProtectionActionRecord(
                    DateTimeOffset.UtcNow,
                    result.ApplicationName,
                    result.Outcome,
                    request.Intensity,
                    request.ConsecutiveAdultFrames,
                    request.AverageAdultConfidence,
                    request.SustainedDuration,
                    request.Reason));
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
            {
                Trace.WriteLine($"Aegis could not write local action log: {ex.Message}");
            }

            Trace.WriteLine(
                $"Aegis safe close outcome for {result.ApplicationName} (PID {request.ProcessId}): " +
                $"{result.Outcome} ({result.Diagnostic}).");

            var (state, summary, error) = result.Outcome switch
            {
                CloseOutcome.ClosedGracefully => (
                    CaptureHealthState.Inactive,
                    $"Closed {result.ApplicationName} safely after confirmed adult content.",
                    (string?)null),
                CloseOutcome.ForceClosed => (
                    CaptureHealthState.Inactive,
                    $"Force closed {result.ApplicationName} safely after WM_CLOSE timeout.",
                    (string?)null),
                CloseOutcome.Failed => (
                    CaptureHealthState.QualityWarning,
                    $"Could not close {result.ApplicationName}.",
                    result.Diagnostic),
                _ => (
                    CaptureHealthState.Inactive,
                    $"Close action skipped for {result.ApplicationName} ({result.Outcome}).",
                    (string?)null)
            };

            PublishCaptureStatus(
                state,
                summary,
                executablePath: request.ExecutablePath,
                lastError: error,
                force: true);
        });
    }

    private sealed record PendingCloseRequest(
        IntPtr WindowHandle,
        int ProcessId,
        string ExecutablePath,
        ProtectionIntensity Intensity,
        int ConsecutiveAdultFrames,
        double AverageAdultConfidence,
        TimeSpan SustainedDuration,
        string Reason,
        int Generation);

    private static void TryEnablePerMonitorDpiAwareness()
    {
        try
        {
            _ = SetProcessDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
        }
        catch (EntryPointNotFoundException)
        {
            Trace.WriteLine("Aegis could not set Per-Monitor V2 DPI awareness on this Windows build.");
        }
    }

    private static void RegisterSystemNotifications()
    {
        _powerCallback = OnPowerSuspendResumeCallback;
        var parameters = new DeviceNotifySubscribeParameters
        {
            Callback = Marshal.GetFunctionPointerForDelegate(_powerCallback),
            Context = IntPtr.Zero
        };

        var registerPowerResult = PowerRegisterSuspendResumeNotification(
            DeviceNotifyCallback,
            ref parameters,
            out _powerNotifyHandle);

        if (registerPowerResult != 0)
        {
            _powerNotifyHandle = IntPtr.Zero;
            Trace.WriteLine($"Aegis could not register suspend/resume callback notification (error {registerPowerResult}).");
        }

        _moduleHandle = GetModuleHandleW(null);
        _notificationWindowProc = NotificationWindowProc;

        var windowClass = new WndClassEx
        {
            Size = (uint)Marshal.SizeOf<WndClassEx>(),
            WindowProc = Marshal.GetFunctionPointerForDelegate(_notificationWindowProc),
            Instance = _moduleHandle,
            MenuName = IntPtr.Zero,
            ClassName = NotificationWindowClassName
        };

        if (RegisterClassExW(in windowClass) != 0)
        {
            _notificationClassRegistered = true;
            _notificationWindowHandle = CreateWindowExW(
                0,
                NotificationWindowClassName,
                string.Empty,
                WsPopup,
                0,
                0,
                0,
                0,
                IntPtr.Zero,
                IntPtr.Zero,
                _moduleHandle,
                IntPtr.Zero);

            if (_notificationWindowHandle == IntPtr.Zero)
            {
                Trace.WriteLine(
                    $"Aegis could not create its hidden display/power notification window (error {Marshal.GetLastWin32Error()}).");
            }
        }
        else
        {
            Trace.WriteLine(
                $"Aegis could not register its hidden display/power notification window class (error {Marshal.GetLastWin32Error()}).");
        }
    }

    private static void UnregisterSystemNotifications()
    {
        if (_notificationWindowHandle != IntPtr.Zero)
        {
            _ = DestroyWindow(_notificationWindowHandle);
            _notificationWindowHandle = IntPtr.Zero;
        }

        if (_notificationClassRegistered)
        {
            _ = UnregisterClassW(NotificationWindowClassName, _moduleHandle);
            _notificationClassRegistered = false;
        }

        if (_powerNotifyHandle != IntPtr.Zero)
        {
            _ = PowerUnregisterSuspendResumeNotification(_powerNotifyHandle);
            _powerNotifyHandle = IntPtr.Zero;
        }
    }

    private static uint OnPowerSuspendResumeCallback(IntPtr context, uint type, IntPtr setting)
    {
        if (type == PbtApmSuspend)
            PostThreadMessage(_mainThreadId, WmPowerStateChanged, new UIntPtr(1), IntPtr.Zero);
        else if (type is PbtApmResumeSuspend or PbtApmResumeAutomatic)
            PostThreadMessage(_mainThreadId, WmPowerStateChanged, UIntPtr.Zero, IntPtr.Zero);

        return 0;
    }

    private static IntPtr NotificationWindowProc(
        IntPtr windowHandle,
        uint message,
        UIntPtr wParam,
        IntPtr lParam)
    {
        if (message == WmDisplayChange)
        {
            PostThreadMessage(_mainThreadId, WmDisplayChanged, UIntPtr.Zero, IntPtr.Zero);
            return IntPtr.Zero;
        }

        if (message == WmPowerBroadcast)
        {
            var eventType = wParam.ToUInt64();
            if (eventType == PbtApmSuspend)
            {
                PostThreadMessage(_mainThreadId, WmPowerStateChanged, new UIntPtr(1), IntPtr.Zero);
                return new IntPtr(1);
            }

            if (eventType is PbtApmResumeSuspend or PbtApmResumeAutomatic)
            {
                PostThreadMessage(_mainThreadId, WmPowerStateChanged, UIntPtr.Zero, IntPtr.Zero);
                return new IntPtr(1);
            }
        }

        return DefWindowProcW(windowHandle, message, wParam, lParam);
    }

    private static void HandlePowerStateChange(bool suspending)
    {
        if (suspending)
        {
            if (_systemSuspended)
                return;

            _systemSuspended = true;
            StopWindowCapture();
            DecisionEngine.ResetTarget();
            ContentClassifier.UnloadModel("System entered sleep.");
            DisableTimer();
            PublishCaptureStatus(
                CaptureHealthState.Suspended,
                "Capture paused while Windows is sleeping.",
                force: true);
            Trace.WriteLine("Aegis suspended window capture for system sleep.");
            return;
        }

        var wasSuspended = _systemSuspended;
        _systemSuspended = false;
        ResetRecoveryState();
        Volatile.Read(ref _captureSession)?.ResetStallTimer();

        if (wasSuspended)
        {
            Trace.WriteLine("Aegis resumed after system wake; re-evaluating foreground application.");
            PublishCaptureStatus(
                CaptureHealthState.Inactive,
                "Resumed from sleep; waiting for a selected application.",
                force: true);
        }

        EvaluateForegroundApplication();
    }

    private static int RunSelfTest()
    {
        try
        {
            var settings = AegisSettingsStore.Load();
            _ = AegisSettingsStore.Normalize(settings);
            var modelPath = AiModelLocations.ResolveModelPath();
            var policy = ProtectionPolicy.ForIntensity(settings.Intensity);
            Trace.WriteLine(
                $"Aegis Activity Agent self-test passed. Selected applications: {settings.ProtectedApplicationPaths.Length}. " +
                $"Local model present: {modelPath is not null}. " +
                $"Decision policy: {policy.Intensity} ({policy.RequiredConsecutiveFrames} frames @ {policy.AdultConfidenceThreshold:F2}).");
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
            _configuredIntensity = settings.Intensity;
            _captureIntervalMilliseconds = GetEffectiveCaptureIntervalMilliseconds(
                _configuredIntensity,
                out _);
            DecisionEngine.SetIntensity(settings.Intensity);
            PermanentlyBlockedCaptureTargets.Clear();
            ResetRecoveryState();

            if (!_protectionEnabled)
            {
                DecisionEngine.ResetAll();
                ContentClassifier.UnloadModel("Protection disabled in settings.");
                PublishCaptureStatus(
                    CaptureHealthState.Inactive,
                    "Protection is disabled in local settings.",
                    force: true);
            }
            else if (settings.ProtectedApplicationPaths.Length == 0)
            {
                DecisionEngine.ResetAll();
                ContentClassifier.UnloadModel("No protected applications selected.");
                PublishCaptureStatus(
                    CaptureHealthState.Inactive,
                    "No applications selected for protection.",
                    force: true);
            }
            else
            {
                PublishCaptureStatus(
                    CaptureHealthState.Inactive,
                    "Monitoring ready; waiting for a selected application.",
                    force: true);
            }

            Trace.WriteLine(
                $"Aegis Activity Agent loaded {Volatile.Read(ref _selectedApplications).Length} selected application(s) (intensity={settings.Intensity}, intervalMs={_captureIntervalMilliseconds}).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   JsonException or ArgumentException or SecurityException)
        {
            // Invalid or unreadable settings must never broaden protection to other apps.
            Volatile.Write(ref _selectedApplications, Array.Empty<string>());
            _protectionEnabled = false;
            DecisionEngine.ResetAll();
            ContentClassifier.UnloadModel("Local settings could not be read.");
            PublishCaptureStatus(
                CaptureHealthState.Unavailable,
                "Could not read local settings; protection is inactive.",
                lastError: ex.Message,
                force: true);
            Trace.WriteLine($"Aegis could not read local settings; protection is inactive: {ex.Message}");
        }
    }

    private static int GetEffectiveCaptureIntervalMilliseconds(
        ProtectionIntensity intensity,
        out bool powerSaving)
    {
        var baseInterval = intensity switch
        {
            ProtectionIntensity.Light => 2_500,
            ProtectionIntensity.Balanced => 1_000,
            ProtectionIntensity.Strict => 500,
            _ => 1_000
        };

        powerSaving = false;
        if (!GetSystemPowerStatus(out var status))
            return baseInterval;

        var onBattery = status.AcLineStatus == 0;
        var batterySaverOn = status.SystemStatusFlag != 0;
        var lowBattery = onBattery && status.BatteryLifePercent <= 20;

        if (batterySaverOn || lowBattery)
        {
            powerSaving = true;
            return Math.Min(baseInterval * 2, MaximumBatterySaverCaptureIntervalMilliseconds);
        }

        if (onBattery)
        {
            powerSaving = true;
            return Math.Min((int)(baseInterval * 1.5), MaximumBatterySaverCaptureIntervalMilliseconds);
        }

        return baseInterval;
    }

    private static void ResetRecoveryState()
    {
        _captureRetryAfterUtc = DateTimeOffset.MinValue;
        Interlocked.Exchange(ref _captureRecoveryFailureCount, 0);
        _consecutiveDeviceLostCount = 0;
        _preferWarpOnNextCapture = false;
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
        if (_systemSuspended)
        {
            SetApplicationActive(false, 0, null);
            DisableTimer();
            return;
        }

        var selectedApplications = Volatile.Read(ref _selectedApplications);
        if (!_protectionEnabled || selectedApplications.Length == 0)
        {
            SetApplicationActive(false, 0, null);
            DisableTimer();
            return;
        }

        var foregroundWindow = GetForegroundWindow();
        if (foregroundWindow == IntPtr.Zero || IsIconic(foregroundWindow))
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
            var resolvedProcessId = checked((int)processId);
            var executablePath = GetProcessImagePath(resolvedProcessId);

            if (string.IsNullOrWhiteSpace(executablePath) ||
                !SelectedApplicationMatcher.IsSelected(executablePath, selectedApplications))
            {
                SetApplicationActive(false, 0, null);
                DisableTimer();
                return;
            }

            _captureIntervalMilliseconds = GetEffectiveCaptureIntervalMilliseconds(
                _configuredIntensity,
                out var powerSaving);

            var idleMilliseconds = GetIdleMilliseconds();
            var isRecentlyUsed = idleMilliseconds <= UserIdleThresholdMilliseconds;

            var timerInterval = isRecentlyUsed
                ? (powerSaving ? ActiveCheckIntervalBatteryMilliseconds : ActiveCheckIntervalAcMilliseconds)
                : (powerSaving ? IdleCheckIntervalBatteryMilliseconds : IdleCheckIntervalAcMilliseconds);

            EnableTimer(timerInterval);

            SetApplicationActive(
                isRecentlyUsed,
                isRecentlyUsed ? resolvedProcessId : 0,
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
        var wasActive = _applicationActive;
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
                if (_lastRecoveryTargetWindow != windowHandle || _lastRecoveryTargetProcessId != processId)
                {
                    ResetRecoveryState();
                    _lastRecoveryTargetWindow = windowHandle;
                    _lastRecoveryTargetProcessId = processId;
                }

                Trace.WriteLine(
                    $"Aegis selected application became active: {executablePath} (PID {processId}, HWND {windowHandle}).");
            }
            else
            {
                StopWindowCapture();
                DecisionEngine.ResetTarget();
                ContentClassifier.UnloadModel("Selected application is no longer active or user is idle.");

                if (wasActive)
                {
                    // Promptly reclaim transient capture/ONNX memory once the user leaves
                    // the selected app or goes idle without blocking the message loop.
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);
                }

                if (!_systemSuspended)
                {
                    var inactiveSummary = !_protectionEnabled
                        ? "Protection is disabled in local settings."
                        : Volatile.Read(ref _selectedApplications).Length == 0
                            ? "No applications selected for protection."
                            : "No selected application is active; capture is paused.";
                    PublishCaptureStatus(CaptureHealthState.Inactive, inactiveSummary);
                }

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
        if (_systemSuspended)
            return;

        var currentSession = Volatile.Read(ref _captureSession);
        if (currentSession is not null &&
            currentSession.IsFor(
                windowHandle,
                processId,
                executablePath,
                _captureIntervalMilliseconds))
        {
            if (currentSession.HasDeviceBeenLost())
            {
                Trace.WriteLine(
                    $"Aegis detected a lost D3D11 device for PID {processId}; scheduling recovery.");
                StopWindowCapture();
                HandleDeviceLostFailure(
                    windowHandle,
                    processId,
                    executablePath,
                    "proactive D3D11 device removal check");
                return;
            }

            if (!currentSession.IsFrameStreamStalled(
                    TimeSpan.FromSeconds(CaptureFrameStallTimeoutSeconds)))
            {
                return;
            }

            Trace.WriteLine(
                $"Aegis detected a stalled capture frame stream for PID {processId}; the capture session will be recreated after a cooldown.");
            StopWindowCapture();
            ScheduleCaptureRecovery(
                windowHandle,
                processId,
                executablePath,
                "capture frame stream stalled");
            return;
        }

        StopWindowCapture();

        if (IsCaptureTargetPermanentlyBlocked(
                windowHandle, processId, executablePath, _captureIntervalMilliseconds))
        {
            PublishCaptureStatus(
                CaptureHealthState.Unavailable,
                "Capture is unavailable for this window until it or settings change.",
                executablePath: executablePath,
                lastError: "non-retryable capture failure");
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
                    new IntPtr((int)stopDisposition)),
                _preferWarpOnNextCapture);

            capture.FrameCaptured += OnCapturedWindowFrame;
            capture.Start();
            Volatile.Write(ref _captureSession, capture);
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

            if (WindowCaptureSession.IsDeviceLostException(ex))
            {
                HandleDeviceLostFailure(
                    windowHandle,
                    processId,
                    executablePath,
                    $"capture session start device loss: {ex.Message}");
            }
            else if (WindowCaptureSession.IsRetryableFailure(ex))
            {
                ScheduleCaptureRecovery(
                    windowHandle,
                    processId,
                    executablePath,
                    $"capture session start failed: {ex.Message}");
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
        PublishCaptureStatus(
            CaptureHealthState.Unavailable,
            "Capture disabled for the current window until it or settings change.",
            executablePath: executablePath,
            lastError: reason,
            force: true);
        Trace.WriteLine(
            $"Aegis disabled capture retries for HWND {windowHandle}, PID {processId}, until the target or settings change ({reason}).");
    }

    private sealed record CaptureBlock(
        IntPtr WindowHandle,
        int ProcessId,
        string ExecutablePath,
        int IntervalMilliseconds);

    private static void HandleDeviceLostFailure(
        IntPtr windowHandle,
        int processId,
        string? executablePath,
        string reason)
    {
        _lastRecoveryTargetWindow = windowHandle;
        _lastRecoveryTargetProcessId = processId;
        var deviceLostCount = ++_consecutiveDeviceLostCount;

        if (deviceLostCount == 1)
        {
            _captureRetryAfterUtc = DateTimeOffset.UtcNow.AddSeconds(DeviceLostInitialDelaySeconds);
            PublishCaptureStatus(
                CaptureHealthState.Recovering,
                $"Graphics device reset; retrying capture in {DeviceLostInitialDelaySeconds}s.",
                executablePath: executablePath,
                lastError: reason,
                force: true);
            Trace.WriteLine(
                $"Aegis scheduled fast capture recovery in {DeviceLostInitialDelaySeconds} seconds after {reason}.");
            return;
        }

        if (!_preferWarpOnNextCapture)
        {
            _preferWarpOnNextCapture = true;
            Trace.WriteLine(
                $"Aegis escalated capture recovery to the software WARP D3D11 adapter after {deviceLostCount} consecutive device-lost events.");
        }

        ScheduleCaptureRecovery(windowHandle, processId, executablePath, reason);
    }

    private static void ScheduleCaptureRecovery(
        IntPtr windowHandle,
        int processId,
        string? executablePath,
        string reason)
    {
        _lastRecoveryTargetWindow = windowHandle;
        _lastRecoveryTargetProcessId = processId;

        var failureCount = Interlocked.Increment(ref _captureRecoveryFailureCount);
        var backoffStep = Math.Min(failureCount - 1, CaptureRecoveryMaximumBackoffSteps - 1);
        var delaySeconds = Math.Min(
            CaptureRecoveryInitialDelaySeconds * (1 << backoffStep),
            CaptureRecoveryMaximumDelaySeconds);

        _captureRetryAfterUtc = DateTimeOffset.UtcNow.AddSeconds(delaySeconds);
        PublishCaptureStatus(
            CaptureHealthState.Recovering,
            $"Capture interrupted; retrying in {delaySeconds}s (attempt {failureCount}).",
            executablePath: executablePath,
            usingWarpFallback: _preferWarpOnNextCapture,
            lastError: reason,
            force: true);
        Trace.WriteLine(
            $"Aegis scheduled capture recovery in {delaySeconds} seconds after {reason} (consecutive recovery failure {failureCount}).");
    }

    private static void StopWindowCapture()
    {
        var capture = Interlocked.Exchange(ref _captureSession, null);
        _activeCaptureGeneration = 0;
        // Reset frame-sequence cursor so the next capture session starts cleanly;
        // active target cooldown is preserved by ResetTarget().
        DecisionEngine.ResetTarget();
        FrameConsumer.ResetTarget();

        if (capture is null)
            return;

        capture.FrameCaptured -= OnCapturedWindowFrame;
        capture.Dispose();
    }

    private static void OnCapturedWindowFrame(CapturedWindowFrame frame)
    {
        // A successfully delivered frame proves the recreated device/session is live.
        Interlocked.Exchange(ref _captureRecoveryFailureCount, 0);
        _consecutiveDeviceLostCount = 0;

        FrameConsumer.Consume(frame);

        var classification = ContentClassifier.Classify(frame);
        var engineState = ContentClassifier.State;
        if (Interlocked.Exchange(ref _lastReportedAiEngineState, (int)engineState) != (int)engineState)
        {
            Trace.WriteLine(
                $"Aegis local AI engine state changed: {engineState} ({ContentClassifier.LastDiagnostic ?? "ok"}).");
        }

        var session = Volatile.Read(ref _captureSession);
        if (session is not null)
        {
            var decision = DecisionEngine.Evaluate(
                frame.WindowHandle.ToInt64(),
                session.ExecutablePath,
                classification);

            if (decision.Action == ProtectionAction.Monitor)
            {
                Trace.WriteLine($"Aegis decision monitor (PID {frame.ProcessId}): {decision.Summary}");
            }
            else if (decision.Action == ProtectionAction.CloseApplication)
            {
                var generation = _activeCaptureGeneration;
                if (generation != 0)
                {
                    PendingCloseRequests.Enqueue(new PendingCloseRequest(
                        frame.WindowHandle,
                        frame.ProcessId,
                        session.ExecutablePath,
                        DecisionEngine.CurrentPolicy.Intensity,
                        decision.ConsecutiveAdultFrames,
                        decision.AverageAdultConfidence,
                        decision.SustainedDuration,
                        decision.Summary,
                        generation));

                    // Dispatch to the main thread so StopWindowCapture never runs inside _frameLock.
                    PostThreadMessage(
                        _mainThreadId,
                        WmCloseTargetRequested,
                        new UIntPtr(unchecked((uint)generation)),
                        IntPtr.Zero);
                }
            }
        }

        var invalidOrDropped = session is null
            ? 0
            : session.InvalidFramesDropped + session.OverlappingFramesDropped;

        var (state, summary) = frame.Quality switch
        {
            CaptureFrameQuality.ProtectedByDisplayAffinity => (
                CaptureHealthState.ProtectedWindow,
                "Window restricts capture (display affinity); treated as Uncertain."),
            CaptureFrameQuality.LikelyTransparentOrEmpty => (
                CaptureHealthState.QualityWarning,
                "Captured frame appears empty or transparent; treated as Uncertain."),
            CaptureFrameQuality.LikelyDarkOrBlank => (
                CaptureHealthState.QualityWarning,
                "Captured frame appears near-black or blank; treated as Uncertain."),
            _ => engineState switch
            {
                AiEngineState.Ready => (
                    CaptureHealthState.Active,
                    "Capturing active selected window; local AI engine ready."),
                AiEngineState.ModelMissing => (
                    CaptureHealthState.Active,
                    "Capturing active selected window; local AI model not installed."),
                AiEngineState.Error => (
                    CaptureHealthState.QualityWarning,
                    "Capturing active selected window; local AI engine error."),
                _ => (
                    CaptureHealthState.Active,
                    "Capturing active selected window into temporary memory.")
            }
        };

        PublishCaptureStatus(
            state,
            summary,
            executablePath: session?.ExecutablePath,
            captureWidth: frame.Width,
            captureHeight: frame.Height,
            dpi: frame.Dpi,
            usingWarpFallback: session?.IsUsingWarpAdapter ?? false,
            invalidFrames: invalidOrDropped,
            lastError: engineState == AiEngineState.Error ? ContentClassifier.LastDiagnostic : null);
    }

    private static void PublishCaptureStatus(
        CaptureHealthState state,
        string summary,
        string? executablePath = null,
        int? captureWidth = null,
        int? captureHeight = null,
        uint? dpi = null,
        bool usingWarpFallback = false,
        long invalidFrames = 0,
        string? lastError = null,
        bool force = false)
    {
        var appName = string.IsNullOrWhiteSpace(executablePath)
            ? null
            : Path.GetFileName(executablePath);
        var signature =
            $"{state}|{appName}|{captureWidth}|{captureHeight}|{dpi}|{usingWarpFallback}|{lastError}";
        var now = DateTimeOffset.UtcNow;

        lock (StatusWriteLock)
        {
            if (!force &&
                signature == _lastStatusSignature &&
                _lastStatusWriteUtc != DateTimeOffset.MinValue &&
                now - _lastStatusWriteUtc < StatusUpdateThrottleInterval)
            {
                return;
            }

            try
            {
                var snapshot = FrameConsumer.GetSnapshot(invalidFrames);
                AgentStatusStore.Save(new AgentCaptureStatus(
                    state,
                    summary,
                    now,
                    appName,
                    captureWidth,
                    captureHeight,
                    dpi,
                    usingWarpFallback,
                    snapshot.DeliveredFrames,
                    snapshot.ProtectedFrames,
                    snapshot.DarkOrBlankFrames,
                    snapshot.TransparentFrames,
                    snapshot.InvalidFrames,
                    lastError));

                _lastStatusSignature = signature;
                _lastStatusWriteUtc = now;
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
            {
                Trace.WriteLine($"Aegis could not publish local capture status: {ex.Message}");
            }
        }
    }

    private sealed class DiagnosticsCaptureFrameConsumer : ICaptureFrameConsumer
    {
        private int _reportedFrameProcessId;
        private int _reportedQualityProcessId;
        private long _deliveredFrames;
        private long _protectedFrames;
        private long _darkOrBlankFrames;
        private long _transparentFrames;

        public void Consume(CapturedWindowFrame frame)
        {
            if (!frame.IsValidFrameLayout())
                return;

            Interlocked.Increment(ref _deliveredFrames);

            if (Interlocked.CompareExchange(ref _reportedFrameProcessId, frame.ProcessId, 0) == 0)
            {
                Trace.WriteLine(
                    $"Aegis captured the selected foreground window into transient memory: " +
                    $"{frame.Width}x{frame.Height}, BGRA8, DPI {frame.Dpi}, PID {frame.ProcessId}.");
            }

            switch (frame.Quality)
            {
                case CaptureFrameQuality.ProtectedByDisplayAffinity:
                    Interlocked.Increment(ref _protectedFrames);
                    ReportQualityWarningOnce(
                        frame.ProcessId,
                        "display affinity restricts capture; frames are treated as Uncertain and never cause a block.");
                    break;
                case CaptureFrameQuality.LikelyTransparentOrEmpty:
                    Interlocked.Increment(ref _transparentFrames);
                    ReportQualityWarningOnce(
                        frame.ProcessId,
                        "sampled frame is fully transparent/empty; advisory warning treated as Uncertain.");
                    break;
                case CaptureFrameQuality.LikelyDarkOrBlank:
                    Interlocked.Increment(ref _darkOrBlankFrames);
                    ReportQualityWarningOnce(
                        frame.ProcessId,
                        "sampled frame is near-black and may be blank/protected; advisory warning treated as Uncertain.");
                    break;
            }
        }

        public CaptureDeliveryStats GetSnapshot(long invalidFrames) =>
            new(
                Interlocked.Read(ref _deliveredFrames),
                Interlocked.Read(ref _protectedFrames),
                Interlocked.Read(ref _darkOrBlankFrames),
                Interlocked.Read(ref _transparentFrames),
                invalidFrames);

        public void ResetTarget()
        {
            Interlocked.Exchange(ref _reportedFrameProcessId, 0);
            Interlocked.Exchange(ref _reportedQualityProcessId, 0);
        }

        private void ReportQualityWarningOnce(int processId, string message)
        {
            if (Interlocked.CompareExchange(ref _reportedQualityProcessId, processId, 0) == 0)
                Trace.WriteLine($"Aegis capture quality warning for PID {processId}: {message}");
        }
    }

    private static bool IsCaptureStillAuthorized(IntPtr windowHandle, int processId, string executablePath)
    {
        if (_systemSuspended ||
            !_protectionEnabled ||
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

        var path = new StringBuilder(1024);
        var pathLength = (uint)path.Capacity;
        if (QueryFullProcessImageName(processHandle, 0, path, ref pathLength))
            return path.ToString();

        var error = Marshal.GetLastWin32Error();
        if (error != ErrorInsufficientBuffer)
            throw new System.ComponentModel.Win32Exception(error);

        path = new StringBuilder(32768);
        pathLength = (uint)path.Capacity;
        if (!QueryFullProcessImageName(processHandle, 0, path, ref pathLength))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        return path.ToString();
    }

    private delegate void WinEventDelegate(
        IntPtr hook, uint eventType, IntPtr windowHandle,
        int objectId, int childId, uint eventThread, uint eventTime);

    private delegate IntPtr WndProcDelegate(
        IntPtr windowHandle, uint message, UIntPtr wParam, IntPtr lParam);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint DeviceNotifyCallbackRoutine(IntPtr context, uint type, IntPtr setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceNotifySubscribeParameters
    {
        public IntPtr Callback;
        public IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size;
        public uint Style;
        public IntPtr WindowProc;
        public int ClassExtra;
        public int WindowExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public IntPtr MenuName;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string ClassName;
        public IntPtr SmallIcon;
    }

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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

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

    [DllImport("powrprof.dll")]
    private static extern uint PowerRegisterSuspendResumeNotification(
        uint flags,
        ref DeviceNotifySubscribeParameters recipient,
        out IntPtr registrationHandle);

    [DllImport("powrprof.dll")]
    private static extern uint PowerUnregisterSuspendResumeNotification(IntPtr registrationHandle);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(in WndClassEx windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClassW(string className, IntPtr instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint exStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr windowHandle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(
        IntPtr windowHandle,
        uint message,
        UIntPtr wParam,
        IntPtr lParam);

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
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo lastInputInfo);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern UIntPtr SetTimer(
        IntPtr window, UIntPtr timerId, uint interval, IntPtr timerCallback);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool KillTimer(IntPtr window, UIntPtr timerId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessage(out NativeMessage message, IntPtr window, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(in NativeMessage message);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(in NativeMessage message);
}
```[cite: 3]

---

