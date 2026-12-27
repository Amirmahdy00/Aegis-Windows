using System.Text.Json;
using Aegis.Capture;
using Aegis.Inference;
using Aegis.Policy;
using Aegis.ProcessControl;
using Aegis.SessionAgent;
using Aegis.SharedContracts;
using Aegis.Storage;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Aegis.DesktopGui;

public sealed class MainForm : Form
{
    private const int MaxSessionLogEntries = 200;
    private const string VirtualHostName = "aegis.local";
    private static readonly Color ShellBackgroundColor = Color.FromArgb(0x0F, 0x0E, 0x13);
    private static readonly JsonSerializerOptions BridgeJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _configPath;
    private readonly string _auditPath;
    private readonly string _stateDir;
    private readonly JsonConfigStore _configStore;
    private readonly TamperGuardStateStore _tamperStateStore;
    private readonly HeartbeatFileStore _heartbeatStore;
    private readonly RunningProcessEnumerator _processEnumerator = new();
    private readonly Win32WindowDiscovery _windowDiscovery = new();
    private readonly StartupRegistrationHelper _startupHelper = new();
    private readonly IWindowCaptureAdapter _captureAdapter;

    private readonly WebView2 _webView = new()
    {
        Dock = DockStyle.Fill,
        DefaultBackgroundColor = ShellBackgroundColor
    };
    private bool _webViewReady;

    private readonly NotifyIcon _trayIcon;
    private readonly ToolStripMenuItem _trayStatusItem = new("Status: Inactive") { Enabled = false };
    private Icon? _currentTrayIcon;
    private bool _wasScheduleActiveInSession;
    private bool _isAutoExitingAfterSchedule;
    private System.Windows.Forms.Timer? _exitDelayTimer;

    private readonly LinkedList<string> _sessionLogEntries = new();

    private AegisUserConfig _config = AegisUserConfig.CreateConservativeDefaults();
    private OnnxContentClassifier _classifier;
    private MonitoringHost? _monitoringHost;

    public MainForm(string configPath, string auditPath)
    {
        _configPath = configPath;
        _auditPath = auditPath;
        _configStore = new JsonConfigStore(configPath);

        var stateDir = Path.GetDirectoryName(_configPath);
        if (string.IsNullOrWhiteSpace(stateDir))
            stateDir = AppContext.BaseDirectory;
        _stateDir = stateDir;
        _tamperStateStore = new TamperGuardStateStore(Path.Combine(_stateDir, "tamper-guard.json"));
        _heartbeatStore = new HeartbeatFileStore(Path.Combine(_stateDir, "heartbeat.json"));

        _captureAdapter = OperatingSystem.IsWindows()
            ? new Win32WindowCaptureAdapter(_windowDiscovery)
            : new WindowsGraphicsCaptureAdapterStub();
        _classifier = new OnnxContentClassifier(null);

        Text = "Aegis-Windows (Stage A v1 — Fail-Closed)";
        BackColor = ShellBackgroundColor;
        Size = new Size(1280, 860);
        MinimumSize = new Size(920, 620);
        StartPosition = FormStartPosition.CenterScreen;

        Controls.Add(_webView);

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Open Aegis-Windows", null, (_, _) => ShowAndActivate());
        trayMenu.Items.Add(_trayStatusItem);
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("Exit", null, (_, _) => Close());

        _currentTrayIcon = TrayIconFactory.CreateShieldIcon(TrayBadgeState.Inactive);
        _trayIcon = new NotifyIcon
        {
            Icon = _currentTrayIcon,
            Text = "Aegis-Windows (Inactive — Fail-Closed)",
            ContextMenuStrip = trayMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ShowAndActivate();

        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized)
            {
                HideToTray();
            }
        };

        FormClosing += (_, e) =>
        {
            var isOsForcedClose = e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing;
            if (!_isAutoExitingAfterSchedule && !isOsForcedClose && !EnforceTamperGuard(TamperSensitiveAction.ExitApplication, "Exit application"))
            {
                e.Cancel = true;
                HideToTray();
                return;
            }

            if (_monitoringHost is not null)
            {
                var host = _monitoringHost;
                _monitoringHost = null;
                try
                {
                    Task.Run(() => host.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(3));
                }
                catch
                {
                    // Bounded shutdown; do not block exit indefinitely.
                }
            }
            _classifier.Dispose();
        };

        FormClosed += (_, _) =>
        {
            _exitDelayTimer?.Stop();
            _exitDelayTimer?.Dispose();
            _exitDelayTimer = null;
            _webViewReady = false;
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _currentTrayIcon?.Dispose();
            _currentTrayIcon = null;
        };

        Shown += async (_, _) =>
        {
            var hasAutoStartArg = Environment.GetCommandLineArgs()
                .Any(a => string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase));
            if (hasAutoStartArg || EvaluateScheduleActiveNow())
            {
                StartMonitoring();
            }
            if (hasAutoStartArg)
            {
                HideToTray();
            }

            await InitializeWebViewAsync();
        };

        LoadConfigSafe();
        ReloadClassifier();
        PushStateSnapshot();
    }

    private async Task InitializeWebViewAsync()
    {
        if (IsDisposed)
            return;

        try
        {
            var userDataDir = Path.Combine(_stateDir, "WebView2");
            Directory.CreateDirectory(userDataDir);

            var environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: userDataDir);

            if (IsDisposed)
                return;

            await _webView.EnsureCoreWebView2Async(environment);

            var core = _webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsStatusBarEnabled = false;

            var wwwrootDir = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            if (!Directory.Exists(wwwrootDir))
            {
                ShowWebViewFallback(
                    $"UI bundle folder not found:\n{wwwrootDir}\n\n" +
                    "Reinstall Aegis-Windows Lite or verify wwwroot/ assets were published.");
                return;
            }

            core.SetVirtualHostNameToFolderMapping(
                VirtualHostName,
                wwwrootDir,
                CoreWebView2HostResourceAccessKind.Allow);

            core.WebMessageReceived += OnWebMessageReceived;
            _webViewReady = true;

            core.Navigate($"https://{VirtualHostName}/index.html");
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            AppendSessionLog($"WEBVIEW2-MISSING: {ex.Message}");
            const string message =
                "Microsoft Edge WebView2 Runtime is required to display the Aegis-Windows interface, " +
                "but it was not found on this PC.\n\n" +
                "Protection monitoring continues in the system tray if active. " +
                "Install the Evergreen WebView2 Runtime from Microsoft and relaunch Aegis-Windows.";
            ShowWebViewFallback(message);
            MessageBox.Show(message, "Aegis-Windows — WebView2 Runtime Missing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            AppendSessionLog($"WEBVIEW2-ERROR: {ex.Message}");
            var message =
                $"Failed to initialize the Aegis-Windows interface:\n\n{ex.Message}\n\n" +
                "Protection monitoring continues in the system tray if active.";
            ShowWebViewFallback(message);
            MessageBox.Show(message, "Aegis-Windows — Interface Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowWebViewFallback(string message)
    {
        if (IsDisposed)
            return;

        _webViewReady = false;
        _webView.Visible = false;

        var fallback = new Label
        {
            Dock = DockStyle.Fill,
            BackColor = ShellBackgroundColor,
            ForeColor = Color.FromArgb(0xF5, 0xF2, 0xFA),
            Font = new Font("Segoe UI", 10.5f, FontStyle.Regular),
            TextAlign = ContentAlignment.MiddleCenter,
            Padding = new Padding(32),
            Text = message
        };
        Controls.Add(fallback);
        fallback.BringToFront();
    }

    private void SendBridgeMessage(string type, object payload)
    {
        if (!_webViewReady || IsDisposed || _webView.IsDisposed || _webView.CoreWebView2 is null)
            return;

        void Post()
        {
            if (!_webViewReady || IsDisposed || _webView.IsDisposed || _webView.CoreWebView2 is null)
                return;

            try
            {
                var json = JsonSerializer.Serialize(new { type, payload }, BridgeJsonOptions);
                _webView.CoreWebView2.PostWebMessageAsJson(json);
            }
            catch (Exception ex)
            {
                AppendSessionLog($"BRIDGE-SEND-ERROR ({type}): {ex.Message}");
            }
        }

        if (InvokeRequired)
            BeginInvoke(Post);
        else
            Post();
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp) || typeProp.ValueKind != JsonValueKind.String)
                return;

            var type = typeProp.GetString() ?? string.Empty;
            switch (type)
            {
                case "ready":
                case "state.refresh":
                    PushStateSnapshot();
                    break;

                case "monitoring.start":
                    StartMonitoring();
                    PushStateSnapshot();
                    break;

                case "monitoring.pause":
                    await PauseMonitoringAsync();
                    PushStateSnapshot();
                    break;

                case "monitoring.runSingleCheck":
                    await RunSingleCheckAsync();
                    PushStateSnapshot();
                    break;

                case "window.minimize":
                    HideToTray();
                    break;

                case "window.close":
                    Close();
                    break;
            }
        }
        catch (Exception ex)
        {
            AppendSessionLog($"BRIDGE-RECV-ERROR: {ex.Message}");
        }
    }

    private object BuildStateSnapshotPayload()
    {
        var eval = BuildScheduleEngine().Evaluate(DateTimeOffset.UtcNow);
        var (tamperValid, tamperState, tamperReason) = _tamperStateStore.Load();
        var pendingCount = tamperValid && tamperState is not null ? tamperState.PendingChanges.Count : 0;

        return new
        {
            monitoringRunning = _monitoringHost is { IsRunning: true },
            scheduleActive = eval.IsActive,
            scheduleReasonCode = eval.ReasonCode,
            activeWindowId = eval.ActiveWindowId,
            captureAdapter = _captureAdapter.GetType().Name,
            allowWholeDesktopFallback = _captureAdapter.AllowWholeDesktopFallback,
            modelReady = _classifier.IsModelReady,
            modelStatusReason = _classifier.StatusReason,
            modelSource = string.IsNullOrWhiteSpace(_config.ModelManifestPath) ? "bundled" : "configured",
            targetCount = _config.Targets.Count,
            scheduleWindowCount = _config.ScheduleWindows.Count,
            pendingCooldownCount = pendingCount,
            tamperStateAvailable = tamperValid,
            tamperReasonCode = tamperReason,
            detectionSettingsLocked = IsDetectionSettingsLocked(),
            startWithWindows = _config.StartWithWindows,
            timeZoneId = TimeZoneInfo.Local.Id,
            timeZoneDisplayName = TimeZoneInfo.Local.DisplayName,
            configPath = _configPath
        };
    }

    private void PushStateSnapshot() =>
        SendBridgeMessage("state.snapshot", BuildStateSnapshotPayload());

    private ScheduleEngine BuildScheduleEngine()
    {
        var engine = new ScheduleEngine();
        engine.SetWindows(_config.ScheduleWindows.Select(w => w.ToDomainWindow()));
        return engine;
    }

    private bool EvaluateScheduleActiveNow()
    {
        try
        {
            return BuildScheduleEngine().Evaluate(DateTimeOffset.UtcNow).IsActive;
        }
        catch
        {
            // Fail closed if schedule evaluation throws.
            return true;
        }
    }

    private bool IsDetectionSettingsLocked() =>
        _monitoringHost is { IsRunning: true } || EvaluateScheduleActiveNow();

    private bool HasDetectionSettingsChanged(AegisUserConfig updated) =>
        Math.Abs(updated.PositiveThresholdPlaceholder - _config.PositiveThresholdPlaceholder) > 0.0001 ||
        updated.ConfirmationCountPlaceholder != _config.ConfirmationCountPlaceholder ||
        updated.GracePeriodMsPlaceholder != _config.GracePeriodMsPlaceholder ||
        updated.MaxFrameAgeMsPlaceholder != _config.MaxFrameAgeMsPlaceholder ||
        updated.QueueCapacityPlaceholder != _config.QueueCapacityPlaceholder ||
        updated.CpuThreadLimitPlaceholder != _config.CpuThreadLimitPlaceholder ||
        !string.Equals(updated.ModelManifestPath ?? string.Empty, _config.ModelManifestPath ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    private TamperGuard CreateTamperGuard()
    {
        var (isValid, state, _) = _tamperStateStore.Load();
        var pending = isValid && state is not null ? state.PendingChanges : null;
        return new TamperGuard(BuildScheduleEngine(), initialPendingChanges: pending);
    }

    private bool EnforceTamperGuard(TamperSensitiveAction action, string actionLabel)
    {
        var guard = CreateTamperGuard();
        var result = guard.EvaluateAction(action, DateTimeOffset.UtcNow);
        if (result.Allowed)
            return true;

        var windowLabel = string.IsNullOrWhiteSpace(result.ActiveWindowId) ? "active" : result.ActiveWindowId;
        var msg = $"Action blocked during active enforcement window '{windowLabel}': {actionLabel} ({result.ReasonCode}). " +
                  "Loosening or removal changes can be tracked under Settings -> Pending Cooldown Requests.";
        AppendSessionLog($"TAMPER-GUARD: {msg}");
        MessageBox.Show(msg, "Aegis-Windows — Locked During Active Window", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    private void UpdateTrayBadge(TrayBadgeState state, string text)
    {
        if (IsDisposed) return;

        var nextIcon = TrayIconFactory.CreateShieldIcon(state);
        var previous = _currentTrayIcon;
        _currentTrayIcon = nextIcon;
        _trayIcon.Icon = nextIcon;
        _trayIcon.Text = text.Length <= 63 ? text : text[..63];
        _trayStatusItem.Text = text.Length <= 63 ? $"Status: {text}" : $"Status: {text[..55]}";
        previous?.Dispose();
    }

    private void AppendSessionLog(string entry)
    {
        // Newest-at-top keeps the latest tick visible immediately in memory for on-demand bridge queries.
        _sessionLogEntries.AddFirst(entry);
        while (_sessionLogEntries.Count > MaxSessionLogEntries)
            _sessionLogEntries.RemoveLast();
    }

    private string? ResolveEffectiveManifestPath()
    {
        if (!string.IsNullOrWhiteSpace(_config.ModelManifestPath))
            return _config.ModelManifestPath;

        var bundled = Path.Combine(AppContext.BaseDirectory, "models", "model-manifest.json");
        return File.Exists(bundled) ? bundled : null;
    }

    private void ReloadClassifier()
    {
        _classifier.Dispose();
        var effectivePath = ResolveEffectiveManifestPath();
        _classifier = OnnxContentClassifier.FromManifestFile(effectivePath, _config.CpuThreadLimitPlaceholder);
    }

    private void HideToTray()
    {
        ShowInTaskbar = false;
        Hide();
    }

    private void ShowAndActivate()
    {
        ShowInTaskbar = true;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void LoadConfigSafe()
    {
        var load = _configStore.Load();
        if (load.IsValid && load.Config is not null)
        {
            _config = load.Config;
            return;
        }

        _config = AegisUserConfig.CreateConservativeDefaults();
        AppendSessionLog($"FAIL-CLOSED: Config load failed ({load.ReasonCode}): {load.Detail}\r\nUsing safe empty in-memory defaults until corrected.");
    }

    private SessionAgentOrchestrator CreateOrchestrator()
    {
        var schedule = BuildScheduleEngine();

        var registry = new TargetRegistry();
        foreach (var t in _config.Targets)
            registry.Register(t);

        var queue = new BoundedDropOldestQueue<CapturedFrame>(_config.QueueCapacityPlaceholder);
        var decisionEngine = new DecisionEngine(new DecisionConfig(
            _config.PositiveThresholdPlaceholder,
            _config.ConfirmationCountPlaceholder,
            TimeSpan.FromMilliseconds(_config.MaxFrameAgeMsPlaceholder),
            TimeSpan.FromMilliseconds(_config.GracePeriodMsPlaceholder)));
        var controller = new ProcessController(new LiveProcessInspector());

        return new SessionAgentOrchestrator(
            schedule, registry, _captureAdapter, queue, _classifier, decisionEngine, controller, CreateAuditStore(), _windowDiscovery);
    }

    private void StartMonitoring()
    {
        if (_monitoringHost is { IsRunning: true })
            return;

        _monitoringHost = new MonitoringHost(
            CreateOrchestrator(),
            _processEnumerator,
            MonitoringHost.DefaultIdleCadence,
            elevatedCadence: MonitoringHost.DefaultElevatedCadence,
            heartbeatStore: _heartbeatStore,
            isScheduleActive: EvaluateScheduleActiveNow);
        _monitoringHost.SnapshotUpdated += OnMonitoringSnapshot;
        _monitoringHost.Start();

        var scheduleActiveNow = EvaluateScheduleActiveNow();
        _wasScheduleActiveInSession = scheduleActiveNow;
        _isAutoExitingAfterSchedule = false;

        try
        {
            _heartbeatStore.Write(new AgentHeartbeat(
                ProcessId: Environment.ProcessId,
                LastHeartbeatUtc: DateTimeOffset.UtcNow,
                ScheduleActive: scheduleActiveNow,
                ActiveWindowId: null,
                Version: "lite"));
        }
        catch
        {
            // Best-effort initial heartbeat; MonitoringHost continues refreshing every tick.
        }

        var state = _classifier.IsModelReady ? TrayBadgeState.ActiveHealthy : TrayBadgeState.DegradedFailClosed;
        var label = _classifier.IsModelReady ? "Active" : "Active (Fail-Closed)";
        UpdateTrayBadge(state, $"Aegis-Windows ({label})");
        PushStateSnapshot();
    }

    private async Task PauseMonitoringAsync()
    {
        if (!EnforceTamperGuard(TamperSensitiveAction.PauseMonitoring, "Pause monitoring"))
            return;

        if (_monitoringHost is not null)
        {
            await _monitoringHost.StopAsync();
            _monitoringHost = null;
        }

        UpdateTrayBadge(TrayBadgeState.Inactive, "Aegis-Windows (Inactive — Fail-Closed)");
        PushStateSnapshot();
    }

    private async Task BeginScheduleEndedExitAsync()
    {
        if (_isAutoExitingAfterSchedule)
            return;

        _isAutoExitingAfterSchedule = true;
        _wasScheduleActiveInSession = false;

        if (_monitoringHost is not null)
        {
            var host = _monitoringHost;
            _monitoringHost = null;
            try
            {
                await host.StopAsync();
            }
            catch
            {
                // Best-effort stop during scheduled exit.
            }
        }

        try
        {
            _heartbeatStore.Write(new AgentHeartbeat(
                ProcessId: Environment.ProcessId,
                LastHeartbeatUtc: DateTimeOffset.UtcNow,
                ScheduleActive: false,
                ActiveWindowId: null,
                Version: "lite"));
        }
        catch
        {
            // Best-effort final heartbeat so WatchdogService does not relaunch.
        }

        UpdateTrayBadge(TrayBadgeState.Inactive, "Schedule finished — closing");
        AppendSessionLog("Scheduled monitoring window finished. Stopping and exiting.");
        PushStateSnapshot();

        _trayIcon.ShowBalloonTip(
            3000,
            "Aegis-Windows Lite",
            "The scheduled monitoring window has finished. Exiting now.",
            ToolTipIcon.Info);

        _exitDelayTimer?.Stop();
        _exitDelayTimer?.Dispose();
        _exitDelayTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        _exitDelayTimer.Tick += (_, _) =>
        {
            _exitDelayTimer?.Stop();
            _exitDelayTimer?.Dispose();
            _exitDelayTimer = null;
            Close();
        };
        _exitDelayTimer.Start();
    }

    private void OnMonitoringSnapshot(MonitoringSnapshot snapshot)
    {
        if (IsDisposed || !IsHandleCreated)
            return;

        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed) return;

                var badgeState = !snapshot.IsRunning
                    ? TrayBadgeState.Inactive
                    : snapshot.Health.Overall == ComponentHealth.Healthy
                        ? TrayBadgeState.ActiveHealthy
                        : TrayBadgeState.DegradedFailClosed;

                var statusLabel = snapshot.IsRunning ? $"Active-{snapshot.Health.Overall}" : "Inactive";
                UpdateTrayBadge(badgeState, $"Aegis-Windows ({statusLabel})");

                string? logEntry = null;
                if (snapshot.LastDecision is not null)
                {
                    logEntry = FormatCheckOutput("Last tick", snapshot.LastTickUtc, snapshot.LastDecision, snapshot.Health, snapshot.Telemetry);
                    AppendSessionLog(logEntry);
                }

                var isScheduleActiveNow = EvaluateScheduleActiveNow();
                if (_monitoringHost is { IsRunning: true } && !_isAutoExitingAfterSchedule)
                {
                    if (isScheduleActiveNow)
                    {
                        _wasScheduleActiveInSession = true;
                    }
                    else if (_wasScheduleActiveInSession)
                    {
                        _ = BeginScheduleEndedExitAsync();
                        return;
                    }
                }

                SendBridgeMessage("monitoring.snapshot", new
                {
                    isRunning = snapshot.IsRunning,
                    tickCount = snapshot.TickCount,
                    lastTickUtc = snapshot.LastTickUtc,
                    healthOverall = snapshot.Health.Overall.ToString(),
                    healthStatusCode = snapshot.Health.StatusCode,
                    statusLabel,
                    scheduleActive = isScheduleActiveNow,
                    lastLogEntry = logEntry
                });
                PushStateSnapshot();
            });
        }
        catch (ObjectDisposedException)
        {
            // Form closed while background tick completed.
        }
    }

    private JsonLinesAuditStore CreateAuditStore() =>
        new(_auditPath, new AuditStoreOptions(TimeSpan.FromDays(_config.AuditRetentionDaysPlaceholder), _config.AuditMaxEntriesPlaceholder));

    private async Task RunSingleCheckAsync()
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var orchestrator = CreateOrchestrator();
        var procs = _processEnumerator.EnumerateAccessibleProcesses();
        if (procs.Count == 0)
        {
            var emptyMsg = $"Check completed at {nowUtc:O}\r\nNo accessible running processes found.";
            AppendSessionLog(emptyMsg);
            SendBridgeMessage("monitoring.singleCheck", new { output = emptyMsg });
            return;
        }

        var selected = orchestrator.SelectCandidatesForTick(procs);
        EnforcementDecision last;
        if (selected.Count > 0)
        {
            last = await orchestrator.TickAsync(selected[0], nowUtc);
            for (var i = 1; i < selected.Count && last.Action == EnforcementAction.None; i++)
            {
                last = await orchestrator.TickAsync(selected[i], nowUtc);
            }
        }
        else
        {
            last = await orchestrator.TickAsync(procs[0], nowUtc);
        }

        var formatted = FormatCheckOutput("Check completed at", nowUtc, last, orchestrator.CurrentHealth, orchestrator.LastTelemetry);
        AppendSessionLog(formatted);
        SendBridgeMessage("monitoring.singleCheck", new
        {
            output = formatted,
            action = last.Action.ToString(),
            reason = last.ReasonCode,
            failClosed = last.FailClosed
        });
    }

    private static string FormatCheckOutput(
        string prefix,
        DateTimeOffset timestampUtc,
        EnforcementDecision decision,
        HealthState health,
        OrchestratorTelemetry? telemetry)
    {
        var scoreText = telemetry?.LastScore is double s
            ? $"{s:F4} (threshold: {telemetry.Threshold:F2})"
            : $"n/a (threshold: {telemetry?.Threshold.ToString("F2") ?? "n/a"})";
        var confirmText = telemetry is not null
            ? $"{telemetry.ConsecutivePositives}/{telemetry.ConfirmationCount}"
            : "0/0";
        var targetText = telemetry?.MatchedPolicyId is not null
            ? $"{telemetry.MatchedPolicyId} (PID {telemetry.MatchedProcessId?.ToString() ?? "?"}) — {telemetry.EnforcementMode}"
            : "none";
        var captureText = telemetry is not null && telemetry.InspectedWindowCount > 0
            ? $"{telemetry.CaptureStatus} ({telemetry.InspectedWindowCount} window{(telemetry.InspectedWindowCount == 1 ? "" : "s")} inspected)"
            : telemetry?.CaptureStatus ?? "unknown";
        var modelErrLine = !string.IsNullOrWhiteSpace(telemetry?.ClassifierError)
            ? $"\r\nClassifier Detail: {telemetry.ClassifierError}"
            : string.Empty;

        return
            $"{prefix} {timestampUtc:O}\r\n" +
            $"Target: {targetText}\r\n" +
            $"Capture: {captureText}\r\n" +
            $"Score: {scoreText} | Confirmations: {confirmText}\r\n" +
            $"Action: {decision.Action}\r\n" +
            $"Reason: {telemetry?.DecisionReason ?? decision.ReasonCode}\r\n" +
            $"FailClosed: {decision.FailClosed}\r\n" +
            $"Health: {health.Overall} ({health.StatusCode}){modelErrLine}";
    }
}
