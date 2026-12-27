using Aegis.Capture;
using Aegis.Inference;
using Aegis.Policy;
using Aegis.ProcessControl;
using Aegis.SessionAgent;
using Aegis.SharedContracts;
using Aegis.Storage;

namespace Aegis.DesktopGui;

public sealed class MainForm : Form
{
    private const int MaxSessionLogEntries = 200;

    private readonly string _configPath;
    private readonly string _auditPath;
    private readonly JsonConfigStore _configStore;
    private readonly TamperGuardStateStore _tamperStateStore;
    private readonly HeartbeatFileStore _heartbeatStore;
    private readonly RunningProcessEnumerator _processEnumerator = new();
    private readonly Win32WindowDiscovery _windowDiscovery = new();
    private readonly StartupRegistrationHelper _startupHelper = new();
    private readonly IWindowCaptureAdapter _captureAdapter;

    private readonly NotifyIcon _trayIcon;
    private readonly ToolStripMenuItem _trayStatusItem = new("Status: Inactive") { Enabled = false };
    private Icon? _currentTrayIcon;
    private bool _wasScheduleActiveInSession;
    private bool _isAutoExitingAfterSchedule;
    private System.Windows.Forms.Timer? _exitDelayTimer;

    private readonly Label _lblScheduleState = new();
    private readonly Label _lblCaptureState = new();
    private readonly Label _lblModelState = new();
    private readonly Label _lblCounts = new();
    private readonly Label _lblMonitoringState = new();
    private readonly Button _btnStart = new();
    private readonly Button _btnPause = new();
    private readonly Button _btnToggleLogs = new();
    private readonly TextBox _txtRunOutput = new();
    private readonly LinkedList<string> _sessionLogEntries = new();

    private readonly ListView _lvRunning = new();
    private readonly ListView _lvTargets = new();
    private readonly RadioButton _rbRunningApps = new();
    private readonly RadioButton _rbInstalledApps = new();
    private readonly CheckBox _chkOnlyWithWindows = new();
    private readonly TextBox _txtSigner = new();
    private readonly CheckBox _chkAllowTerminate = new();

    private readonly ListView _lvWindows = new();
    private readonly TextBox _txtWindowId = new();
    private readonly TextBox _txtStart = new();
    private readonly TextBox _txtEnd = new();
    private readonly TextBox _txtTimeZone = new();
    private readonly DateTimePicker _dtpStartDate = new();
    private readonly DateTimePicker _dtpEndDate = new();
    private readonly Dictionary<DayOfWeek, CheckBox> _dayCheckboxes = new();

    private readonly NumericUpDown _numThreshold = new();
    private readonly NumericUpDown _numConfirmCount = new();
    private readonly NumericUpDown _numGraceMs = new();
    private readonly NumericUpDown _numMaxFrameAgeMs = new();
    private readonly NumericUpDown _numQueueCapacity = new();
    private readonly NumericUpDown _numCpuThreads = new();
    private readonly NumericUpDown _numRetentionDays = new();
    private readonly NumericUpDown _numMaxAuditEntries = new();
    private readonly TextBox _txtModelManifestPath = new();
    private readonly Button _btnBrowseManifest = new();
    private readonly Label _lblModelVerifyStatus = new();
    private readonly CheckBox _chkStartWithWindows = new();
    private readonly ListView _lvPendingChanges = new();
    private readonly Label _lblPendingStatus = new();

    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private TabPage? _statusTab;
    private bool _logsVisible;
    private bool _sessionLogDirty;

    private AegisUserConfig _config = AegisUserConfig.CreateConservativeDefaults();
    private IReadOnlyList<ProcessInstanceId> _lastRunning = Array.Empty<ProcessInstanceId>();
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
        _tamperStateStore = new TamperGuardStateStore(Path.Combine(stateDir, "tamper-guard.json"));
        _heartbeatStore = new HeartbeatFileStore(Path.Combine(stateDir, "heartbeat.json"));

        _captureAdapter = OperatingSystem.IsWindows()
            ? new Win32WindowCaptureAdapter(_windowDiscovery)
            : new WindowsGraphicsCaptureAdapterStub();
        _classifier = new OnnxContentClassifier(null);

        Text = "Aegis-Windows (Stage A v1 — Fail-Closed)";
        Size = new Size(960, 720);
        MinimumSize = new Size(820, 560);
        StartPosition = FormStartPosition.CenterScreen;

        _statusTab = BuildStatusTab();
        _tabs.TabPages.Add(_statusTab);
        _tabs.TabPages.Add(BuildTargetsTab());
        _tabs.TabPages.Add(BuildScheduleTab());
        _tabs.TabPages.Add(BuildSettingsTab());
        _tabs.SelectedIndexChanged += (_, _) =>
        {
            if (_tabs.SelectedTab == _statusTab)
            {
                if (_logsVisible)
                    RenderSessionLogIfDirty();
            }
            else if (_txtRunOutput.TextLength > 0)
            {
                // Release rendered TextBox buffer when leaving the tab to keep memory light.
                _txtRunOutput.Clear();
                _sessionLogDirty = _sessionLogEntries.Count > 0;
            }
        };
        Controls.Add(_tabs);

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
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _currentTrayIcon?.Dispose();
            _currentTrayIcon = null;
        };

        Shown += (_, _) =>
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
        };

        LoadConfigSafe();
        ReloadClassifier();
        LoadSettingsControls();
        RefreshStatus();
        RefreshTargetsSource();
        RefreshTargetsList();
        RefreshWindowsList();
        RefreshPendingChangesList();
    }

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

    private void UpdateSensitivityControlsLockState()
    {
        var enabled = !IsDetectionSettingsLocked();
        _numThreshold.Enabled = enabled;
        _numConfirmCount.Enabled = enabled;
        _numGraceMs.Enabled = enabled;
        _numMaxFrameAgeMs.Enabled = enabled;
        _numQueueCapacity.Enabled = enabled;
        _numCpuThreads.Enabled = enabled;
        _txtModelManifestPath.Enabled = enabled;
        _btnBrowseManifest.Enabled = enabled;
    }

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
        // Newest-at-top keeps the latest tick visible immediately without forcing scroll jumps.
        _sessionLogEntries.AddFirst(entry);
        while (_sessionLogEntries.Count > MaxSessionLogEntries)
            _sessionLogEntries.RemoveLast();

        _sessionLogDirty = true;
        if (_logsVisible && Visible && WindowState != FormWindowState.Minimized && _tabs.SelectedTab == _statusTab)
        {
            RenderSessionLogIfDirty();
        }
    }

    private void SetLogsVisible(bool visible)
    {
        _logsVisible = visible;
        _btnToggleLogs.Text = visible ? "Hide Logs" : "Show Logs";
        _txtRunOutput.Visible = visible;

        if (visible)
        {
            RenderSessionLogIfDirty(force: true);
        }
        else
        {
            // Release rendered TextBox buffer while logs are hidden to keep memory light.
            _txtRunOutput.Clear();
            _sessionLogDirty = _sessionLogEntries.Count > 0;
        }
    }

    private void RenderSessionLogIfDirty(bool force = false)
    {
        if (!_logsVisible || !Visible || WindowState == FormWindowState.Minimized || _tabs.SelectedTab != _statusTab)
            return;
        if (!force && !_sessionLogDirty)
            return;

        _txtRunOutput.Text = _sessionLogEntries.Count == 0
            ? string.Empty
            : string.Join("\r\n------------------------------------------------------------\r\n", _sessionLogEntries);
        _sessionLogDirty = false;
    }

    private void CopySessionLog()
    {
        if (_txtRunOutput.Visible && _txtRunOutput.SelectionLength > 0)
        {
            Clipboard.SetText(_txtRunOutput.SelectedText);
            return;
        }

        if (_sessionLogEntries.Count > 0)
            Clipboard.SetText(string.Join("\r\n------------------------------------------------------------\r\n", _sessionLogEntries));
    }

    private void ClearSessionLog()
    {
        _sessionLogEntries.Clear();
        _txtRunOutput.Clear();
        _sessionLogDirty = false;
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

        if (_classifier.IsModelReady)
        {
            var sourceLabel = string.IsNullOrWhiteSpace(_config.ModelManifestPath) ? "bundled" : "configured";
            _lblModelVerifyStatus.Text = $"Verified & Ready ({sourceLabel}: {_classifier.StatusReason})";
            _lblModelVerifyStatus.ForeColor = Color.DarkGreen;
        }
        else
        {
            _lblModelVerifyStatus.Text = $"Fail-Closed / Unverified ({_classifier.StatusReason})";
            _lblModelVerifyStatus.ForeColor = Color.DarkRed;
        }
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
        if (_logsVisible && _tabs.SelectedTab == _statusTab)
        {
            RenderSessionLogIfDirty();
        }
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

    private TabPage BuildStatusTab()
    {
        var page = new TabPage("Status & Health");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), RowCount = 8, ColumnCount = 1 };

        var banner = new Label
        {
            Text = "Transparency & Safety Notice: Closing a target application may cause unsaved data loss. " +
                   "No cloud inference, no frame persistence, no whole-desktop fallback, and no recursive process-tree termination are enabled.",
            AutoSize = true,
            Dock = DockStyle.Fill,
            ForeColor = Color.DarkRed,
            Padding = new Padding(0, 0, 0, 8)
        };
        layout.SizeChanged += (_, _) =>
        {
            var maxW = Math.Max(200, layout.ClientSize.Width - layout.Padding.Horizontal - 8);
            banner.MaximumSize = new Size(maxW, 0);
        };

        _lblMonitoringState.AutoSize = true;
        _lblMonitoringState.Font = new Font(Font, FontStyle.Bold);
        _lblMonitoringState.Text = "Monitoring Loop: Inactive";

        _lblScheduleState.AutoSize = true;
        _lblCaptureState.AutoSize = true;
        _lblModelState.AutoSize = true;
        _lblCounts.AutoSize = true;

        var btnPanel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(0, 8, 0, 8) };

        _btnStart.Text = "Start Monitoring";
        _btnStart.AutoSize = true;
        _btnStart.Click += (_, _) => StartMonitoring();

        _btnPause.Text = "Pause Monitoring";
        _btnPause.AutoSize = true;
        _btnPause.Enabled = false;
        _btnPause.Click += async (_, _) => await PauseMonitoringAsync();

        var btnRefresh = new Button { Text = "Refresh Status", AutoSize = true };
        btnRefresh.Click += (_, _) => RefreshStatus();

        var btnRun = new Button { Text = "Run Single Check", AutoSize = true };
        btnRun.Click += async (_, _) => await RunSingleCheckAsync();

        _btnToggleLogs.Text = "Show Logs";
        _btnToggleLogs.AutoSize = true;
        _btnToggleLogs.Click += (_, _) => SetLogsVisible(!_logsVisible);

        var btnRefreshLog = new Button { Text = "Refresh Log", AutoSize = true };
        btnRefreshLog.Click += (_, _) =>
        {
            if (!_logsVisible)
                SetLogsVisible(true);
            else
                RenderSessionLogIfDirty(force: true);
        };

        var btnCopyLog = new Button { Text = "Copy Log", AutoSize = true };
        btnCopyLog.Click += (_, _) => CopySessionLog();

        var btnClearLog = new Button { Text = "Clear Log", AutoSize = true };
        btnClearLog.Click += (_, _) => ClearSessionLog();

        btnPanel.Controls.Add(_btnStart);
        btnPanel.Controls.Add(_btnPause);
        btnPanel.Controls.Add(btnRefresh);
        btnPanel.Controls.Add(btnRun);
        btnPanel.Controls.Add(_btnToggleLogs);
        btnPanel.Controls.Add(btnRefreshLog);
        btnPanel.Controls.Add(btnCopyLog);
        btnPanel.Controls.Add(btnClearLog);

        var logContextMenu = new ContextMenuStrip();
        logContextMenu.Items.Add("Copy", null, (_, _) => CopySessionLog());
        logContextMenu.Items.Add("Select All", null, (_, _) => _txtRunOutput.SelectAll());
        logContextMenu.Items.Add(new ToolStripSeparator());
        logContextMenu.Items.Add("Clear Log", null, (_, _) => ClearSessionLog());

        _txtRunOutput.Multiline = true;
        _txtRunOutput.ReadOnly = true;
        _txtRunOutput.ScrollBars = ScrollBars.Vertical;
        _txtRunOutput.Dock = DockStyle.Fill;
        _txtRunOutput.Visible = false;
        _txtRunOutput.Text = string.Empty;
        _txtRunOutput.ContextMenuStrip = logContextMenu;

        layout.Controls.Add(banner, 0, 0);
        layout.Controls.Add(_lblMonitoringState, 0, 1);
        layout.Controls.Add(_lblScheduleState, 0, 2);
        layout.Controls.Add(_lblCaptureState, 0, 3);
        layout.Controls.Add(_lblModelState, 0, 4);
        layout.Controls.Add(_lblCounts, 0, 5);
        layout.Controls.Add(btnPanel, 0, 6);
        layout.Controls.Add(_txtRunOutput, 0, 7);

        for (var i = 0; i < 7; i++)
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        page.Controls.Add(layout);
        return page;
    }

    private TabPage BuildTargetsTab()
    {
        var page = new TabPage("Targets");
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 280 };

        var topPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
        var topHeader = new Label { Text = "Select from Running Apps or Installed Apps (or click 'Choose App (.exe)...')", Dock = DockStyle.Top, Height = 22 };

        _lvRunning.Dock = DockStyle.Fill;
        _lvRunning.View = View.Details;
        _lvRunning.FullRowSelect = true;
        _lvRunning.Columns.Add("App", 310);
        _lvRunning.Columns.Add("PID", 70);
        _lvRunning.Columns.Add("Executable Path", 500);

        var topControls = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, 6, 0, 0) };

        _rbRunningApps.Text = "Running Apps";
        _rbRunningApps.AutoSize = true;
        _rbRunningApps.Checked = true;
        _rbRunningApps.Padding = new Padding(0, 3, 6, 0);
        _rbRunningApps.CheckedChanged += (_, _) =>
        {
            if (_rbRunningApps.Checked)
            {
                _chkOnlyWithWindows.Visible = true;
                RefreshTargetsSource();
            }
        };

        _rbInstalledApps.Text = "Installed Apps";
        _rbInstalledApps.AutoSize = true;
        _rbInstalledApps.Padding = new Padding(0, 3, 8, 0);
        _rbInstalledApps.CheckedChanged += (_, _) =>
        {
            if (_rbInstalledApps.Checked)
            {
                _chkOnlyWithWindows.Visible = false;
                RefreshTargetsSource();
            }
        };

        var btnRefreshProc = new Button { Text = "Refresh Apps", AutoSize = true };
        btnRefreshProc.Click += (_, _) => RefreshTargetsSource();

        var btnChooseExe = new Button { Text = "Choose App (.exe)...", AutoSize = true };
        btnChooseExe.Click += (_, _) => ChooseAppExecutable();

        _chkOnlyWithWindows.Text = "Show only apps with open windows";
        _chkOnlyWithWindows.AutoSize = true;
        _chkOnlyWithWindows.Checked = true;
        _chkOnlyWithWindows.Padding = new Padding(8, 3, 4, 0);
        _chkOnlyWithWindows.CheckedChanged += (_, _) => RefreshTargetsSource();

        topControls.Controls.Add(_rbRunningApps);
        topControls.Controls.Add(_rbInstalledApps);
        topControls.Controls.Add(btnRefreshProc);
        topControls.Controls.Add(btnChooseExe);
        topControls.Controls.Add(_chkOnlyWithWindows);
        topControls.Controls.Add(new Label { Text = "Optional Signer:", AutoSize = true, Padding = new Padding(8, 6, 0, 0) });
        _txtSigner.Width = 140;
        topControls.Controls.Add(_txtSigner);

        _chkAllowTerminate.Text = "Allow single-process terminate (opt-in)";
        _chkAllowTerminate.AutoSize = true;
        _chkAllowTerminate.Checked = false;
        topControls.Controls.Add(_chkAllowTerminate);

        var btnAddTarget = new Button { Text = "Add Selected Target", AutoSize = true };
        btnAddTarget.Click += (_, _) => AddSelectedTarget();
        topControls.Controls.Add(btnAddTarget);

        topPanel.Controls.Add(_lvRunning);
        topPanel.Controls.Add(topControls);
        topPanel.Controls.Add(topHeader);
        split.Panel1.Controls.Add(topPanel);

        var botPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
        var botHeader = new Label { Text = "Saved Target Policies (Exact identity match required; never PID-only)", Dock = DockStyle.Top, Height = 22 };

        _lvTargets.Dock = DockStyle.Fill;
        _lvTargets.View = View.Details;
        _lvTargets.FullRowSelect = true;
        _lvTargets.Columns.Add("Policy ID", 120);
        _lvTargets.Columns.Add("Label", 140);
        _lvTargets.Columns.Add("Normalized Path", 380);
        _lvTargets.Columns.Add("Signer", 120);
        _lvTargets.Columns.Add("Single-Terminate", 110);

        var botControls = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36, Padding = new Padding(0, 4, 0, 0) };
        var btnRemoveTarget = new Button { Text = "Remove Selected Target", AutoSize = true };
        btnRemoveTarget.Click += (_, _) => RemoveSelectedTarget();
        botControls.Controls.Add(btnRemoveTarget);

        botPanel.Controls.Add(_lvTargets);
        botPanel.Controls.Add(botControls);
        botPanel.Controls.Add(botHeader);
        split.Panel2.Controls.Add(botPanel);

        page.Controls.Add(split);
        return page;
    }

    private TabPage BuildScheduleTab()
    {
        var page = new TabPage("Schedule");
        var layout = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };

        var header = new Label
        {
            Text = "Local Wall-Clock Enforcement Windows — Start-Inclusive, End-Exclusive [Start, End). Optional inclusive dates; overnight supported.",
            Dock = DockStyle.Top,
            Height = 24
        };

        _lvWindows.Dock = DockStyle.Fill;
        _lvWindows.View = View.Details;
        _lvWindows.FullRowSelect = true;
        _lvWindows.Columns.Add("Window ID", 120);
        _lvWindows.Columns.Add("Start", 60);
        _lvWindows.Columns.Add("End", 60);
        _lvWindows.Columns.Add("Date Range", 160);
        _lvWindows.Columns.Add("Days", 210);
        _lvWindows.Columns.Add("Time Zone", 160);
        _lvWindows.Columns.Add("Enabled", 60);

        var editor = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            WrapContents = true,
            Padding = new Padding(0, 8, 0, 0)
        };
        editor.Controls.Add(new Label { Text = "ID:", AutoSize = true, Padding = new Padding(0, 6, 0, 0) });
        _txtWindowId.Width = 90;
        _txtWindowId.Text = "workday";
        editor.Controls.Add(_txtWindowId);

        editor.Controls.Add(new Label { Text = "Start (HH:mm):", AutoSize = true, Padding = new Padding(8, 6, 0, 0) });
        _txtStart.Width = 55;
        _txtStart.Text = "09:00";
        editor.Controls.Add(_txtStart);

        editor.Controls.Add(new Label { Text = "End (HH:mm):", AutoSize = true, Padding = new Padding(8, 6, 0, 0) });
        _txtEnd.Width = 55;
        _txtEnd.Text = "17:00";
        editor.Controls.Add(_txtEnd);

        editor.Controls.Add(new Label { Text = "Time Zone:", AutoSize = true, Padding = new Padding(8, 6, 0, 0) });
        _txtTimeZone.Width = 170;
        _txtTimeZone.Text = TimeZoneInfo.Local.Id;
        editor.Controls.Add(_txtTimeZone);

        var datePanel = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Padding = new Padding(0, 4, 0, 0) };
        _dtpStartDate.Format = DateTimePickerFormat.Custom;
        _dtpStartDate.CustomFormat = "yyyy-MM-dd";
        _dtpStartDate.ShowCheckBox = true;
        _dtpStartDate.Checked = false;
        _dtpStartDate.Width = 120;

        _dtpEndDate.Format = DateTimePickerFormat.Custom;
        _dtpEndDate.CustomFormat = "yyyy-MM-dd";
        _dtpEndDate.ShowCheckBox = true;
        _dtpEndDate.Checked = false;
        _dtpEndDate.Width = 120;

        datePanel.Controls.Add(new Label { Text = "Start Date (optional):", AutoSize = true, Padding = new Padding(0, 5, 0, 0) });
        datePanel.Controls.Add(_dtpStartDate);
        datePanel.Controls.Add(new Label { Text = "End Date (optional):", AutoSize = true, Padding = new Padding(10, 5, 0, 0) });
        datePanel.Controls.Add(_dtpEndDate);
        editor.Controls.Add(datePanel);

        var daysPanel = new FlowLayoutPanel { Width = 780, Height = 28 };
        foreach (DayOfWeek day in Enum.GetValues<DayOfWeek>())
        {
            var cb = new CheckBox
            {
                Text = day.ToString()[..3],
                AutoSize = true,
                Checked = day is >= DayOfWeek.Monday and <= DayOfWeek.Friday
            };
            _dayCheckboxes[day] = cb;
            daysPanel.Controls.Add(cb);
        }
        editor.Controls.Add(daysPanel);

        var btnAddWin = new Button { Text = "Add / Update Window", AutoSize = true };
        btnAddWin.Click += (_, _) => AddWindow();
        var btnRemoveWin = new Button { Text = "Remove Selected Window", AutoSize = true };
        btnRemoveWin.Click += (_, _) => RemoveSelectedWindow();
        editor.Controls.Add(btnAddWin);
        editor.Controls.Add(btnRemoveWin);

        layout.Controls.Add(_lvWindows);
        layout.Controls.Add(editor);
        layout.Controls.Add(header);
        page.Controls.Add(layout);
        return page;
    }

    private TabPage BuildSettingsTab()
    {
        var page = new TabPage("Settings") { AutoScroll = true };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(14),
            ColumnCount = 2,
            RowCount = 14
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 290));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var note = new Label
        {
            Text = "Placeholder Defaults Notice: Thresholds and timings below are conservative untuned placeholders. Leave manifest path blank to auto-discover the bundled models\\model-manifest.json.",
            AutoSize = true,
            Dock = DockStyle.Fill,
            ForeColor = Color.DarkOrange,
            Padding = new Padding(0, 0, 0, 10)
        };
        layout.SizeChanged += (_, _) =>
        {
            var maxW = Math.Max(200, layout.ClientSize.Width - layout.Padding.Horizontal - 8);
            note.MaximumSize = new Size(maxW, 0);
        };
        layout.Controls.Add(note, 0, 0);
        layout.SetColumnSpan(note, 2);

        _numThreshold.DecimalPlaces = 2;
        _numThreshold.Increment = 0.01M;
        _numThreshold.Minimum = 0.05M;
        _numThreshold.Maximum = 1.00M;

        _numConfirmCount.Minimum = 1;
        _numConfirmCount.Maximum = 20;

        _numGraceMs.Minimum = 0;
        _numGraceMs.Maximum = 60000;
        _numGraceMs.Increment = 500;

        _numMaxFrameAgeMs.Minimum = 500;
        _numMaxFrameAgeMs.Maximum = 60000;
        _numMaxFrameAgeMs.Increment = 500;

        _numQueueCapacity.Minimum = 1;
        _numQueueCapacity.Maximum = 32;

        _numCpuThreads.Minimum = 1;
        _numCpuThreads.Maximum = 16;

        _numRetentionDays.Minimum = 1;
        _numRetentionDays.Maximum = 365;

        _numMaxAuditEntries.Minimum = 100;
        _numMaxAuditEntries.Maximum = 100000;
        _numMaxAuditEntries.Increment = 500;

        AddSettingRow(layout, 1, "Positive Threshold (placeholder):", _numThreshold);
        AddSettingRow(layout, 2, "Confirmation Count (distinct frames):", _numConfirmCount);
        AddSettingRow(layout, 3, "Grace Period (ms, placeholder):", _numGraceMs);
        AddSettingRow(layout, 4, "Max Frame Age (ms, placeholder):", _numMaxFrameAgeMs);
        AddSettingRow(layout, 5, "Bounded Queue Capacity (drop-oldest):", _numQueueCapacity);
        AddSettingRow(layout, 6, "ONNX CPU Thread Limit:", _numCpuThreads);
        AddSettingRow(layout, 7, "Audit Retention (days):", _numRetentionDays);
        AddSettingRow(layout, 8, "Audit Max Entries:", _numMaxAuditEntries);

        var manifestPanel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        _txtModelManifestPath.Width = 340;
        _btnBrowseManifest.Text = "Browse...";
        _btnBrowseManifest.AutoSize = true;
        _btnBrowseManifest.Click += (_, _) => BrowseModelManifest();
        manifestPanel.Controls.Add(_txtModelManifestPath);
        manifestPanel.Controls.Add(_btnBrowseManifest);
        layout.Controls.Add(new Label { Text = "Override Model Manifest (.json):", AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 0, 6) }, 0, 9);
        layout.Controls.Add(manifestPanel, 1, 9);

        _lblModelVerifyStatus.AutoSize = true;
        layout.Controls.Add(new Label { Text = "Model Verification Status:", AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 0, 6) }, 0, 10);
        layout.Controls.Add(_lblModelVerifyStatus, 1, 10);

        _chkStartWithWindows.Text = "Start with Windows (current user, opt-in HKCU Run entry)";
        _chkStartWithWindows.AutoSize = true;
        _chkStartWithWindows.Checked = false;
        layout.Controls.Add(_chkStartWithWindows, 1, 11);

        var btnSave = new Button { Text = "Save Settings & Re-Verify Model", AutoSize = true };
        btnSave.Click += (_, _) => SaveSettings();
        layout.Controls.Add(btnSave, 1, 12);

        var pendingGroup = new GroupBox
        {
            Text = "Pending Cooldown Requests (Metadata Only)",
            Dock = DockStyle.Top,
            Height = 190,
            Padding = new Padding(8),
            Margin = new Padding(0, 12, 0, 0)
        };

        _lvPendingChanges.Dock = DockStyle.Fill;
        _lvPendingChanges.View = View.Details;
        _lvPendingChanges.FullRowSelect = true;
        _lvPendingChanges.MultiSelect = false;
        _lvPendingChanges.Columns.Add("Request ID", 100);
        _lvPendingChanges.Columns.Add("Action", 130);
        _lvPendingChanges.Columns.Add("Target ID", 110);
        _lvPendingChanges.Columns.Add("Requested (UTC)", 145);
        _lvPendingChanges.Columns.Add("Eligible (UTC)", 145);
        _lvPendingChanges.Columns.Add("Status", 75);

        _lblPendingStatus.AutoSize = true;
        _lblPendingStatus.Padding = new Padding(8, 6, 0, 0);
        _lblPendingStatus.ForeColor = Color.DimGray;

        var pendingControls = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            WrapContents = true,
            Padding = new Padding(0, 6, 0, 0)
        };

        var btnRefreshPending = new Button { Text = "Refresh Pending", AutoSize = true };
        btnRefreshPending.Click += (_, _) => RefreshPendingChangesList();

        var btnCancelPending = new Button { Text = "Cancel Selected", AutoSize = true };
        btnCancelPending.Click += (_, _) => CancelSelectedPendingChange();

        var btnApplyPending = new Button { Text = "Apply Ready Change", AutoSize = true };
        btnApplyPending.Click += (_, _) => ApplySelectedPendingChange();

        pendingControls.Controls.Add(btnRefreshPending);
        pendingControls.Controls.Add(btnCancelPending);
        pendingControls.Controls.Add(btnApplyPending);
        pendingControls.Controls.Add(_lblPendingStatus);

        pendingGroup.Controls.Add(_lvPendingChanges);
        pendingGroup.Controls.Add(pendingControls);

        layout.Controls.Add(pendingGroup, 0, 13);
        layout.SetColumnSpan(pendingGroup, 2);

        page.Controls.Add(layout);
        return page;
    }

    private void RefreshPendingChangesList()
    {
        _lvPendingChanges.Items.Clear();

        var (isValid, state, reasonCode) = _tamperStateStore.Load();
        if (!isValid || state is null)
        {
            _lblPendingStatus.Text = $"State unavailable ({reasonCode})";
            _lblPendingStatus.ForeColor = Color.DarkRed;
            return;
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var ordered = state.PendingChanges
            .OrderBy(p => p.AppliesAtUtc)
            .ThenBy(p => p.RequestedAtUtc)
            .ToList();

        foreach (var pending in ordered)
        {
            var isReady = nowUtc >= pending.AppliesAtUtc;
            var shortId = pending.ChangeId.ToString("N")[..8];
            var item = new ListViewItem(shortId) { Tag = pending };
            item.SubItems.Add(pending.Action.ToString());
            item.SubItems.Add(pending.TargetId ?? "-");
            item.SubItems.Add(pending.RequestedAtUtc.ToString("yyyy-MM-dd HH:mm"));
            item.SubItems.Add(pending.AppliesAtUtc.ToString("yyyy-MM-dd HH:mm"));
            item.SubItems.Add(isReady ? "Ready" : "Waiting");
            _lvPendingChanges.Items.Add(item);
        }

        _lblPendingStatus.Text = ordered.Count == 0
            ? "No pending cooldown requests."
            : $"{ordered.Count} pending request(s).";
        _lblPendingStatus.ForeColor = Color.DimGray;
    }

    private void CancelSelectedPendingChange()
    {
        if (_lvPendingChanges.SelectedItems.Count == 0 ||
            _lvPendingChanges.SelectedItems[0].Tag is not PendingPolicyChange selected)
        {
            MessageBox.Show("Select a pending cooldown request first.", "Pending Cooldown Requests", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var guard = CreateTamperGuard();
        if (!guard.CancelPendingChange(selected.ChangeId))
        {
            RefreshPendingChangesList();
            MessageBox.Show("Selected request was not found in persisted state.", "Pending Cooldown Requests", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _tamperStateStore.Save(guard.SnapshotState(nowUtc));
        AppendSessionLog($"TAMPER-GUARD: Cancelled pending cooldown request {selected.ChangeId:N} ({selected.Action}).");
        RefreshPendingChangesList();
    }

    private void ApplySelectedPendingChange()
    {
        if (_lvPendingChanges.SelectedItems.Count == 0 ||
            _lvPendingChanges.SelectedItems[0].Tag is not PendingPolicyChange selected)
        {
            MessageBox.Show("Select a pending cooldown request first.", "Pending Cooldown Requests", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var guard = CreateTamperGuard();
        var result = guard.TryApplyPendingChange(selected.ChangeId, nowUtc);
        if (!result.Allowed)
        {
            var remainingText = result.RemainingCooldown is { } remaining && remaining > TimeSpan.Zero
                ? $" Remaining cooldown: {remaining.TotalMinutes:F0} min."
                : string.Empty;
            var msg = $"Cannot apply pending change ({selected.Action}): {result.ReasonCode}.{remainingText}";
            AppendSessionLog($"TAMPER-GUARD: {msg}");
            MessageBox.Show(msg, "Pending Cooldown Requests", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            RefreshPendingChangesList();
            return;
        }

        _tamperStateStore.Save(guard.SnapshotState(nowUtc));
        var appliedMsg = $"Cooldown elapsed and pending request cleared: {selected.Action}" +
                         (string.IsNullOrWhiteSpace(selected.TargetId) ? "." : $" (target: {selected.TargetId}).");
        AppendSessionLog($"TAMPER-GUARD: {appliedMsg} ({result.ReasonCode})");
        RefreshPendingChangesList();
        MessageBox.Show(appliedMsg, "Pending Cooldown Requests", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static void AddSettingRow(TableLayoutPanel table, int row, string labelText, Control input)
    {
        table.Controls.Add(new Label { Text = labelText, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 0, 6) }, 0, row);
        input.Width = 140;
        table.Controls.Add(input, 1, row);
    }

    private void BrowseModelManifest()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Select Approved Local model-manifest.json",
            Filter = "JSON Files (*.json)|*.json|All Files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            _txtModelManifestPath.Text = dialog.FileName;
    }

    private void ChooseAppExecutable()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Choose Application Executable (.exe)",
            Filter = "Executable Files (*.exe)|*.exe|All Files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.FileName))
            return;

        if (_chkAllowTerminate.Checked && !ConfirmSingleProcessTerminate())
            return;

        var normalized = TargetRegistry.NormalizePath(dialog.FileName);
        var fileName = Path.GetFileNameWithoutExtension(normalized);
        var id = $"{fileName.ToLowerInvariant()}-file";
        var signer = string.IsNullOrWhiteSpace(_txtSigner.Text) ? null : _txtSigner.Text.Trim();
        var policy = new TargetPolicy(id, fileName, normalized, signer, Enabled: true, AllowSingleProcessTermination: _chkAllowTerminate.Checked);

        _config = _configStore.AddOrUpdateTarget(_config, policy);
        RefreshTargetsList();
        RefreshStatus();
    }

    private bool ConfirmSingleProcessTerminate()
    {
        var confirm = MessageBox.Show(
            "Opting into single-process termination can cause unsaved data loss if enforcement triggers. " +
            "Recursive process-tree kill is NEVER performed. Continue?",
            "Confirm Single-Process Termination Opt-In",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        return confirm == DialogResult.Yes;
    }

    private void LoadSettingsControls()
    {
        _numThreshold.Value = Math.Clamp((decimal)_config.PositiveThresholdPlaceholder, _numThreshold.Minimum, _numThreshold.Maximum);
        _numConfirmCount.Value = Math.Clamp(_config.ConfirmationCountPlaceholder, (int)_numConfirmCount.Minimum, (int)_numConfirmCount.Maximum);
        _numGraceMs.Value = Math.Clamp(_config.GracePeriodMsPlaceholder, (int)_numGraceMs.Minimum, (int)_numGraceMs.Maximum);
        _numMaxFrameAgeMs.Value = Math.Clamp(_config.MaxFrameAgeMsPlaceholder, (int)_numMaxFrameAgeMs.Minimum, (int)_numMaxFrameAgeMs.Maximum);
        _numQueueCapacity.Value = Math.Clamp(_config.QueueCapacityPlaceholder, (int)_numQueueCapacity.Minimum, (int)_numQueueCapacity.Maximum);
        _numCpuThreads.Value = Math.Clamp(_config.CpuThreadLimitPlaceholder, (int)_numCpuThreads.Minimum, (int)_numCpuThreads.Maximum);
        _numRetentionDays.Value = Math.Clamp(_config.AuditRetentionDaysPlaceholder, (int)_numRetentionDays.Minimum, (int)_numRetentionDays.Maximum);
        _numMaxAuditEntries.Value = Math.Clamp(_config.AuditMaxEntriesPlaceholder, (int)_numMaxAuditEntries.Minimum, (int)_numMaxAuditEntries.Maximum);
        _txtModelManifestPath.Text = _config.ModelManifestPath ?? string.Empty;
        _chkStartWithWindows.Checked = _config.StartWithWindows;
        UpdateSensitivityControlsLockState();
    }

    private void SaveSettings()
    {
        var manifestPath = string.IsNullOrWhiteSpace(_txtModelManifestPath.Text) ? null : _txtModelManifestPath.Text.Trim();
        var updated = _config with
        {
            PositiveThresholdPlaceholder = (double)_numThreshold.Value,
            ConfirmationCountPlaceholder = (int)_numConfirmCount.Value,
            GracePeriodMsPlaceholder = (int)_numGraceMs.Value,
            MaxFrameAgeMsPlaceholder = (int)_numMaxFrameAgeMs.Value,
            QueueCapacityPlaceholder = (int)_numQueueCapacity.Value,
            CpuThreadLimitPlaceholder = (int)_numCpuThreads.Value,
            AuditRetentionDaysPlaceholder = (int)_numRetentionDays.Value,
            AuditMaxEntriesPlaceholder = (int)_numMaxAuditEntries.Value,
            ModelManifestPath = manifestPath,
            StartWithWindows = _chkStartWithWindows.Checked
        };

        var detectionChanged = HasDetectionSettingsChanged(updated);
        if (detectionChanged && IsDetectionSettingsLocked())
        {
            if (!EnforceTamperGuard(TamperSensitiveAction.DisableProtection, "Change detection sensitivity / model settings"))
            {
                LoadSettingsControls();
                return;
            }

            var msg = "Detection sensitivity and model settings cannot be changed while monitoring is active.";
            AppendSessionLog($"TAMPER-GUARD: {msg}");
            MessageBox.Show(msg, "Aegis-Windows — Sensitivity Locked", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            LoadSettingsControls();
            return;
        }

        var error = JsonConfigStore.Validate(updated);
        if (error is not null)
        {
            MessageBox.Show(error, "Invalid Settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _configStore.Save(updated);
        _config = updated;
        if (detectionChanged)
            ReloadClassifier();

        if (_startupHelper.IsSupported)
        {
            var exePath = Environment.ProcessPath ?? Application.ExecutablePath;
            _startupHelper.SetEnabled(StartupRegistrationHelper.DefaultEntryName, exePath, updated.StartWithWindows, "--autostart");
        }

        RefreshStatus();
        MessageBox.Show(
            detectionChanged ? "Settings saved and model verification updated." : "Settings saved.",
            "Aegis-Windows",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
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

        _btnStart.Enabled = false;
        _btnPause.Enabled = true;

        var state = _classifier.IsModelReady ? TrayBadgeState.ActiveHealthy : TrayBadgeState.DegradedFailClosed;
        var label = _classifier.IsModelReady ? "Active" : "Active (Fail-Closed)";
        _lblMonitoringState.Text = $"Monitoring Loop: {label}";
        UpdateTrayBadge(state, $"Aegis-Windows ({label})");
        UpdateSensitivityControlsLockState();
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

        _btnStart.Enabled = true;
        _btnPause.Enabled = false;
        _lblMonitoringState.Text = "Monitoring Loop: Inactive";
        UpdateTrayBadge(TrayBadgeState.Inactive, "Aegis-Windows (Inactive — Fail-Closed)");
        UpdateSensitivityControlsLockState();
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

        _btnStart.Enabled = true;
        _btnPause.Enabled = false;
        _lblMonitoringState.Text = "Monitoring Loop: Schedule Ended — Exiting";
        UpdateTrayBadge(TrayBadgeState.Inactive, "Schedule finished — closing");
        AppendSessionLog("Scheduled monitoring window finished. Stopping and exiting.");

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
                _lblMonitoringState.Text = $"Monitoring Loop: {statusLabel} (Ticks: {snapshot.TickCount})";
                UpdateTrayBadge(badgeState, $"Aegis-Windows ({statusLabel})");

                if (snapshot.LastDecision is not null)
                {
                    AppendSessionLog(FormatCheckOutput("Last tick", snapshot.LastTickUtc, snapshot.LastDecision, snapshot.Health, snapshot.Telemetry));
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

                RefreshStatus();
            });
        }
        catch (ObjectDisposedException)
        {
            // Form closed while background tick completed.
        }
    }

    private void RefreshStatus()
    {
        var eval = BuildScheduleEngine().Evaluate(DateTimeOffset.UtcNow);

        var captureName = _captureAdapter.GetType().Name;
        _lblScheduleState.Text = $"Schedule Active: {(eval.IsActive ? "YES" : "NO")} ({eval.ReasonCode}) — Window: {eval.ActiveWindowId ?? "none"}";
        _lblCaptureState.Text = $"Capture Adapter: {captureName} (Whole-desktop fallback: {_captureAdapter.AllowWholeDesktopFallback})";
        _lblModelState.Text = $"ONNX Model Ready: {_classifier.IsModelReady} ({_classifier.StatusReason})";
        _lblCounts.Text = $"Targets: {_config.Targets.Count} | Schedule Windows: {_config.ScheduleWindows.Count} | Config: {_configPath}";
        UpdateSensitivityControlsLockState();
    }

    private void RefreshTargetsSource()
    {
        if (_rbInstalledApps.Checked)
        {
            RefreshInstalledApps();
        }
        else
        {
            RefreshRunningProcesses();
        }
    }

    private void RefreshInstalledApps()
    {
        _lvRunning.Items.Clear();
        var installed = InstalledAppsEnumerator.EnumerateInstalledApps();
        foreach (var app in installed)
        {
            var item = new ListViewItem(app.DisplayName) { Tag = app };
            item.SubItems.Add("—");
            item.SubItems.Add(app.NormalizedExecutablePath);
            _lvRunning.Items.Add(item);
        }
    }

    private void RefreshRunningProcesses()
    {
        _lastRunning = _processEnumerator.EnumerateAccessibleProcesses();
        _lvRunning.Items.Clear();

        var grouped = _lastRunning
            .Where(p => !string.IsNullOrWhiteSpace(p.NormalizedPath))
            .GroupBy(p => p.NormalizedPath, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var ranked = g
                    .Select(p => new
                    {
                        Instance = p,
                        VisibleWindows = _windowDiscovery.EnumerateWindowsForProcess(p.ProcessId)
                            .Count(w => w.IsVisible && !w.IsMinimized &&
                                        ((w.Width == 0 && w.Height == 0) || (w.Width >= 100 && w.Height >= 100)))
                    })
                    .OrderByDescending(x => x.VisibleWindows)
                    .ThenBy(x => x.Instance.ProcessId)
                    .ToList();

                var rep = ranked[0].Instance;
                var totalVisibleWindows = ranked.Sum(x => x.VisibleWindows);
                var instanceCount = ranked.Count;
                var friendlyName = RunningProcessEnumerator.GetFriendlyDisplayName(rep.NormalizedPath);

                return (Representative: rep, DisplayName: friendlyName, VisibleWindowCount: totalVisibleWindows, InstanceCount: instanceCount);
            })
            .Where(x => !_chkOnlyWithWindows.Checked || x.VisibleWindowCount > 0)
            .OrderByDescending(x => x.VisibleWindowCount > 0)
            .ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Representative.NormalizedPath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var entry in grouped)
        {
            var details = new List<string>();
            if (entry.VisibleWindowCount > 0)
                details.Add(entry.VisibleWindowCount == 1 ? "1 window" : $"{entry.VisibleWindowCount} windows");
            if (entry.InstanceCount > 1)
                details.Add($"{entry.InstanceCount} instances");

            var label = details.Count > 0
                ? $"{entry.DisplayName} ({string.Join(", ", details)})"
                : entry.DisplayName;

            var item = new ListViewItem(label) { Tag = entry.Representative };
            item.SubItems.Add(entry.Representative.ProcessId.ToString());
            item.SubItems.Add(entry.Representative.NormalizedPath);
            _lvRunning.Items.Add(item);
        }
    }

    private void RefreshTargetsList()
    {
        _lvTargets.Items.Clear();
        foreach (var t in _config.Targets)
        {
            var item = new ListViewItem(t.PolicyId) { Tag = t };
            item.SubItems.Add(t.DisplayLabel);
            item.SubItems.Add(t.NormalizedExecutablePath);
            item.SubItems.Add(t.RequiredSignerThumbprint ?? "(none)");
            item.SubItems.Add(t.AllowSingleProcessTermination ? "Opted In" : "Graceful Only");
            _lvTargets.Items.Add(item);
        }
    }

    private void AddSelectedTarget()
    {
        if (_lvRunning.SelectedItems.Count == 0)
        {
            MessageBox.Show("Select an app from the list first.", "Aegis-Windows", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string normalizedPath;
        string displayLabel;
        string id;

        if (_lvRunning.SelectedItems[0].Tag is ProcessInstanceId proc)
        {
            if (string.IsNullOrWhiteSpace(proc.NormalizedPath))
            {
                MessageBox.Show("Selected process has no readable executable path and cannot be targeted safely.", "Aegis-Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            normalizedPath = proc.NormalizedPath;
            displayLabel = RunningProcessEnumerator.GetFriendlyDisplayName(normalizedPath);
            id = $"{Path.GetFileNameWithoutExtension(normalizedPath).ToLowerInvariant()}-{proc.ProcessId}";
        }
        else if (_lvRunning.SelectedItems[0].Tag is InstalledAppEntry app)
        {
            normalizedPath = app.NormalizedExecutablePath;
            displayLabel = app.DisplayName;
            id = $"{Path.GetFileNameWithoutExtension(normalizedPath).ToLowerInvariant()}-app";
        }
        else
        {
            return;
        }

        if (_chkAllowTerminate.Checked && !ConfirmSingleProcessTerminate())
            return;

        var signer = string.IsNullOrWhiteSpace(_txtSigner.Text) ? null : _txtSigner.Text.Trim();
        var policy = new TargetPolicy(id, displayLabel, normalizedPath, signer, Enabled: true, AllowSingleProcessTermination: _chkAllowTerminate.Checked);

        _config = _configStore.AddOrUpdateTarget(_config, policy);
        RefreshTargetsList();
        RefreshStatus();
    }

    private void RemoveSelectedTarget()
    {
        if (_lvTargets.SelectedItems.Count == 0 || _lvTargets.SelectedItems[0].Tag is not TargetPolicy target)
            return;

        if (!EnforceTamperGuard(TamperSensitiveAction.RemoveTarget, $"Remove target '{target.PolicyId}'"))
            return;

        _config = _configStore.RemoveTarget(_config, target.PolicyId);
        RefreshTargetsList();
        RefreshStatus();
    }

    private void RefreshWindowsList()
    {
        _lvWindows.Items.Clear();
        foreach (var w in _config.ScheduleWindows)
        {
            var dateRange = (w.StartDate, w.EndDate) switch
            {
                (null or "", null or "") => "Always",
                (var s, null or "") => $"From {s}",
                (null or "", var e) => $"Until {e}",
                (var s, var e) => $"{s} to {e}"
            };

            var item = new ListViewItem(w.WindowId) { Tag = w };
            item.SubItems.Add(w.StartLocal);
            item.SubItems.Add(w.EndLocal);
            item.SubItems.Add(dateRange);
            item.SubItems.Add(string.Join(", ", w.DaysOfWeek.Select(d => d.ToString()[..3])));
            item.SubItems.Add(w.TimeZoneId);
            item.SubItems.Add(w.Enabled ? "Yes" : "No");
            _lvWindows.Items.Add(item);
        }
    }

    private void AddWindow()
    {
        var days = _dayCheckboxes.Where(kv => kv.Value.Checked).Select(kv => kv.Key).ToList();
        var startDate = _dtpStartDate.Checked ? DateOnly.FromDateTime(_dtpStartDate.Value).ToString("yyyy-MM-dd") : null;
        var endDate = _dtpEndDate.Checked ? DateOnly.FromDateTime(_dtpEndDate.Value).ToString("yyyy-MM-dd") : null;

        var window = new ScheduleWindowConfig(
            _txtWindowId.Text.Trim(),
            _txtStart.Text.Trim(),
            _txtEnd.Text.Trim(),
            days,
            string.IsNullOrWhiteSpace(_txtTimeZone.Text) ? TimeZoneInfo.Local.Id : _txtTimeZone.Text.Trim(),
            Enabled: true,
            StartDate: startDate,
            EndDate: endDate);

        try
        {
            _ = window.ToDomainWindow();

            var currentDomain = _config.ScheduleWindows.Select(w => w.ToDomainWindow()).ToList();
            var proposedDomain = _config.ScheduleWindows
                .Where(w => !string.Equals(w.WindowId, window.WindowId, StringComparison.OrdinalIgnoreCase))
                .Append(window)
                .Select(w => w.ToDomainWindow())
                .ToList();

            if (TamperGuard.IsScheduleLoosening(currentDomain, proposedDomain) &&
                !EnforceTamperGuard(TamperSensitiveAction.LoosenSchedule, $"Loosen schedule window '{window.WindowId}'"))
            {
                return;
            }

            _config = _configStore.AddOrUpdateWindow(_config, window);
            RefreshWindowsList();
            RefreshStatus();
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
        {
            MessageBox.Show(ex.Message, "Invalid Schedule Window", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void RemoveSelectedWindow()
    {
        if (_lvWindows.SelectedItems.Count == 0 || _lvWindows.SelectedItems[0].Tag is not ScheduleWindowConfig window)
            return;

        if (!EnforceTamperGuard(TamperSensitiveAction.LoosenSchedule, $"Remove schedule window '{window.WindowId}'"))
            return;

        _config = _configStore.RemoveWindow(_config, window.WindowId);
        RefreshWindowsList();
        RefreshStatus();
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
            AppendSessionLog($"Check completed at {nowUtc:O}\r\nNo accessible running processes found.");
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

        AppendSessionLog(FormatCheckOutput("Check completed at", nowUtc, last, orchestrator.CurrentHealth, orchestrator.LastTelemetry));

        RefreshStatus();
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
