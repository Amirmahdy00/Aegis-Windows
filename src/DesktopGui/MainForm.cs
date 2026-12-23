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
    private readonly string _configPath;
    private readonly string _auditPath;
    private readonly JsonConfigStore _configStore;
    private readonly RunningProcessEnumerator _processEnumerator = new();
    private readonly WindowsGraphicsCaptureAdapterStub _captureStub = new();
    private readonly FailClosedUnverifiedClassifier _classifier = new();

    private readonly NotifyIcon _trayIcon;
    private readonly Label _lblScheduleState = new();
    private readonly Label _lblCaptureState = new();
    private readonly Label _lblModelState = new();
    private readonly Label _lblCounts = new();
    private readonly TextBox _txtRunOutput = new();

    private readonly ListView _lvRunning = new();
    private readonly ListView _lvTargets = new();
    private readonly TextBox _txtSigner = new();
    private readonly CheckBox _chkAllowTerminate = new();

    private readonly ListView _lvWindows = new();
    private readonly TextBox _txtWindowId = new();
    private readonly TextBox _txtStart = new();
    private readonly TextBox _txtEnd = new();
    private readonly TextBox _txtTimeZone = new();
    private readonly Dictionary<DayOfWeek, CheckBox> _dayCheckboxes = new();

    private readonly ListView _lvAudit = new();

    private AegisUserConfig _config = AegisUserConfig.CreateConservativeDefaults();
    private IReadOnlyList<ProcessInstanceId> _lastRunning = Array.Empty<ProcessInstanceId>();

    public MainForm(string configPath, string auditPath)
    {
        _configPath = configPath;
        _auditPath = auditPath;
        _configStore = new JsonConfigStore(configPath);

        Text = "Aegis-Windows (Stage A v1 — Fail-Closed)";
        Size = new Size(920, 640);
        MinimumSize = new Size(780, 520);
        StartPosition = FormStartPosition.CenterScreen;

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildStatusTab());
        tabs.TabPages.Add(BuildTargetsTab());
        tabs.TabPages.Add(BuildScheduleTab());
        tabs.TabPages.Add(BuildAuditTab());
        Controls.Add(tabs);

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Open Aegis-Windows", null, (_, _) => ShowAndActivate());
        trayMenu.Items.Add("Exit", null, (_, _) => Close());

        _trayIcon = new NotifyIcon
        {
            Icon = SystemIcons.Shield,
            Text = "Aegis-Windows (Fail-Closed: model unverified)",
            ContextMenuStrip = trayMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ShowAndActivate();

        FormClosed += (_, _) =>
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        };

        LoadConfigSafe();
        RefreshStatus();
        RefreshRunningProcesses();
        RefreshTargetsList();
        RefreshWindowsList();
        RefreshAuditList();
    }

    private void ShowAndActivate()
    {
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
        _txtRunOutput.Text = $"FAIL-CLOSED: Config load failed ({load.ReasonCode}): {load.Detail}\r\nUsing safe empty in-memory defaults until corrected.";
    }

    private TabPage BuildStatusTab()
    {
        var page = new TabPage("Status & Health");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), RowCount = 7, ColumnCount = 1 };

        var banner = new Label
        {
            Text = "Transparency & Safety Notice: Aegis-Windows is currently in Stage A Fail-Closed mode. " +
                   "Closing a target application may cause unsaved data loss. No cloud inference, no frame persistence, " +
                   "no whole-desktop fallback, and no recursive process-tree termination are enabled.",
            AutoSize = true,
            ForeColor = Color.DarkRed,
            Padding = new Padding(0, 0, 0, 10)
        };

        _lblScheduleState.AutoSize = true;
        _lblScheduleState.Font = new Font(Font, FontStyle.Bold);
        _lblCaptureState.AutoSize = true;
        _lblModelState.AutoSize = true;
        _lblCounts.AutoSize = true;

        var btnPanel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(0, 8, 0, 8) };
        var btnRefresh = new Button { Text = "Refresh Status", AutoSize = true };
        btnRefresh.Click += (_, _) => RefreshStatus();

        var btnRun = new Button { Text = "Run Single Check", AutoSize = true };
        btnRun.Click += async (_, _) => await RunSingleCheckAsync();

        btnPanel.Controls.Add(btnRefresh);
        btnPanel.Controls.Add(btnRun);

        _txtRunOutput.Multiline = true;
        _txtRunOutput.ReadOnly = true;
        _txtRunOutput.ScrollBars = ScrollBars.Vertical;
        _txtRunOutput.Dock = DockStyle.Fill;

        layout.Controls.Add(banner, 0, 0);
        layout.Controls.Add(_lblScheduleState, 0, 1);
        layout.Controls.Add(_lblCaptureState, 0, 2);
        layout.Controls.Add(_lblModelState, 0, 3);
        layout.Controls.Add(_lblCounts, 0, 4);
        layout.Controls.Add(btnPanel, 0, 5);
        layout.Controls.Add(_txtRunOutput, 0, 6);
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        page.Controls.Add(layout);
        return page;
    }

    private TabPage BuildTargetsTab()
    {
        var page = new TabPage("Targets");
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 260 };

        // Top: Live running processes
        var topPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
        var topHeader = new Label { Text = "Accessible Running Processes (Select one to add as an explicit target)", Dock = DockStyle.Top, Height = 22 };

        _lvRunning.Dock = DockStyle.Fill;
        _lvRunning.View = View.Details;
        _lvRunning.FullRowSelect = true;
        _lvRunning.Columns.Add("PID", 70);
        _lvRunning.Columns.Add("Created (UTC)", 190);
        _lvRunning.Columns.Add("Normalized Executable Path", 560);

        var topControls = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(0, 6, 0, 0) };
        var btnRefreshProc = new Button { Text = "Refresh Processes", AutoSize = true };
        btnRefreshProc.Click += (_, _) => RefreshRunningProcesses();

        topControls.Controls.Add(btnRefreshProc);
        topControls.Controls.Add(new Label { Text = "Optional Signer Thumbprint:", AutoSize = true, Padding = new Padding(10, 6, 0, 0) });
        _txtSigner.Width = 170;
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

        // Bottom: Saved targets
        var botPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
        var botHeader = new Label { Text = "Saved Target Policies (Exact identity match required; never PID-only)", Dock = DockStyle.Top, Height = 22 };

        _lvTargets.Dock = DockStyle.Fill;
        _lvTargets.View = View.Details;
        _lvTargets.FullRowSelect = true;
        _lvTargets.Columns.Add("Policy ID", 120);
        _lvTargets.Columns.Add("Label", 140);
        _lvTargets.Columns.Add("Normalized Path", 360);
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
            Text = "Local Wall-Clock Enforcement Windows — Start-Inclusive, End-Exclusive [Start, End). Overnight supported.",
            Dock = DockStyle.Top,
            Height = 24
        };

        _lvWindows.Dock = DockStyle.Fill;
        _lvWindows.View = View.Details;
        _lvWindows.FullRowSelect = true;
        _lvWindows.Columns.Add("Window ID", 130);
        _lvWindows.Columns.Add("Start", 70);
        _lvWindows.Columns.Add("End", 70);
        _lvWindows.Columns.Add("Days", 260);
        _lvWindows.Columns.Add("Time Zone", 200);
        _lvWindows.Columns.Add("Enabled", 70);

        var editor = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 100, Padding = new Padding(0, 8, 0, 0) };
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

        var daysPanel = new FlowLayoutPanel { Width = 860, Height = 28 };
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

    private TabPage BuildAuditTab()
    {
        var page = new TabPage("Audit & Privacy");
        var layout = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };

        var privacyNote = new Label
        {
            Text = "Metadata-Only Audit Store: Zero frames, screenshots, window titles, URLs, thumbnails, or embeddings are stored.",
            Dock = DockStyle.Top,
            Height = 24,
            ForeColor = Color.DarkGreen
        };

        _lvAudit.Dock = DockStyle.Fill;
        _lvAudit.View = View.Details;
        _lvAudit.FullRowSelect = true;
        _lvAudit.Columns.Add("Timestamp (UTC)", 190);
        _lvAudit.Columns.Add("Event Type", 190);
        _lvAudit.Columns.Add("Reason Code", 250);
        _lvAudit.Columns.Add("Policy", 110);
        _lvAudit.Columns.Add("PID", 70);

        var controls = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36, Padding = new Padding(0, 6, 0, 0) };
        var btnRefreshAudit = new Button { Text = "Refresh Audit", AutoSize = true };
        btnRefreshAudit.Click += (_, _) => RefreshAuditList();
        var btnPrune = new Button { Text = "Prune Old Records", AutoSize = true };
        btnPrune.Click += (_, _) => PruneAudit();
        controls.Controls.Add(btnRefreshAudit);
        controls.Controls.Add(btnPrune);

        layout.Controls.Add(_lvAudit);
        layout.Controls.Add(controls);
        layout.Controls.Add(privacyNote);
        page.Controls.Add(layout);
        return page;
    }

    private void RefreshStatus()
    {
        var engine = new ScheduleEngine();
        engine.SetWindows(_config.ScheduleWindows.Select(w => w.ToDomainWindow()));
        var eval = engine.Evaluate(DateTimeOffset.UtcNow);

        _lblScheduleState.Text = $"Schedule Active: {(eval.IsActive ? "YES" : "NO")} ({eval.ReasonCode}) — Window: {eval.ActiveWindowId ?? "none"}";
        _lblCaptureState.Text = $"Capture Adapter: WindowsGraphicsCaptureAdapterStub (Whole-desktop fallback: {_captureStub.AllowWholeDesktopFallback}) — Not yet validated on live WGC";
        _lblModelState.Text = $"ONNX Model Ready: {_classifier.IsModelReady} (Fail-Closed: no verified local model configured)";
        _lblCounts.Text = $"Targets: {_config.Targets.Count} | Schedule Windows: {_config.ScheduleWindows.Count} | Config: {_configPath}";
    }

    private void RefreshRunningProcesses()
    {
        _lastRunning = _processEnumerator.EnumerateAccessibleProcesses();
        _lvRunning.Items.Clear();
        foreach (var p in _lastRunning)
        {
            var item = new ListViewItem(p.ProcessId.ToString()) { Tag = p };
            item.SubItems.Add(p.CreationTimeUtc.ToString("O"));
            item.SubItems.Add(p.NormalizedPath);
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
        if (_lvRunning.SelectedItems.Count == 0 || _lvRunning.SelectedItems[0].Tag is not ProcessInstanceId proc)
        {
            MessageBox.Show("Select a running process from the list first.", "Aegis-Windows", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var fileName = Path.GetFileNameWithoutExtension(proc.NormalizedPath);
        var id = $"{fileName.ToLowerInvariant()}-{proc.ProcessId}";
        var signer = string.IsNullOrWhiteSpace(_txtSigner.Text) ? null : _txtSigner.Text.Trim();
        var policy = new TargetPolicy(id, fileName, proc.NormalizedPath, signer, Enabled: true, AllowSingleProcessTermination: _chkAllowTerminate.Checked);

        _config = _configStore.AddOrUpdateTarget(_config, policy);
        RefreshTargetsList();
        RefreshStatus();
    }

    private void RemoveSelectedTarget()
    {
        if (_lvTargets.SelectedItems.Count == 0 || _lvTargets.SelectedItems[0].Tag is not TargetPolicy target)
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
            var item = new ListViewItem(w.WindowId) { Tag = w };
            item.SubItems.Add(w.StartLocal);
            item.SubItems.Add(w.EndLocal);
            item.SubItems.Add(string.Join(", ", w.DaysOfWeek.Select(d => d.ToString()[..3])));
            item.SubItems.Add(w.TimeZoneId);
            item.SubItems.Add(w.Enabled ? "Yes" : "No");
            _lvWindows.Items.Add(item);
        }
    }

    private void AddWindow()
    {
        var days = _dayCheckboxes.Where(kv => kv.Value.Checked).Select(kv => kv.Key).ToList();
        var window = new ScheduleWindowConfig(
            _txtWindowId.Text.Trim(),
            _txtStart.Text.Trim(),
            _txtEnd.Text.Trim(),
            days,
            string.IsNullOrWhiteSpace(_txtTimeZone.Text) ? TimeZoneInfo.Local.Id : _txtTimeZone.Text.Trim(),
            Enabled: true);

        try
        {
            _ = window.ToDomainWindow();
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

        _config = _configStore.RemoveWindow(_config, window.WindowId);
        RefreshWindowsList();
        RefreshStatus();
    }

    private JsonLinesAuditStore CreateAuditStore() =>
        new(_auditPath, new AuditStoreOptions(TimeSpan.FromDays(_config.AuditRetentionDaysPlaceholder), _config.AuditMaxEntriesPlaceholder));

    private void RefreshAuditList()
    {
        _lvAudit.Items.Clear();
        foreach (var e in CreateAuditStore().ReadAll().OrderByDescending(x => x.TimestampUtc).Take(500))
        {
            var item = new ListViewItem(e.TimestampUtc.ToString("O"));
            item.SubItems.Add(e.EventType.ToString());
            item.SubItems.Add(e.ReasonCode);
            item.SubItems.Add(e.PolicyId ?? "-");
            item.SubItems.Add(e.ProcessId?.ToString() ?? "-");
            _lvAudit.Items.Add(item);
        }
    }

    private void PruneAudit()
    {
        var removed = CreateAuditStore().Prune(DateTimeOffset.UtcNow);
        RefreshAuditList();
        MessageBox.Show($"Pruned {removed} expired or excess metadata audit record(s).", "Audit Pruned", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private async Task RunSingleCheckAsync()
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var schedule = new ScheduleEngine();
        schedule.SetWindows(_config.ScheduleWindows.Select(w => w.ToDomainWindow()));

        var registry = new TargetRegistry();
        foreach (var t in _config.Targets)
            registry.Register(t);

        var queue = new BoundedDropOldestQueue<CapturedFrame>(_config.QueueCapacityPlaceholder);
        var decisionEngine = new DecisionEngine(new DecisionConfig(
            _config.PositiveThresholdPlaceholder,
            _config.ConfirmationCountPlaceholder,
            TimeSpan.FromMilliseconds(_config.MaxFrameAgeMsPlaceholder),
            TimeSpan.FromMilliseconds(_config.GracePeriodMsPlaceholder)));
        var controller = new ProcessController(new NoOpProcessInspector());
        var audit = CreateAuditStore();

        var orchestrator = new SessionAgentOrchestrator(
            schedule, registry, _captureStub, queue, _classifier, decisionEngine, controller, audit);

        var procs = _processEnumerator.EnumerateAccessibleProcesses();
        if (procs.Count == 0)
        {
            _txtRunOutput.Text = "No accessible running processes found.";
            return;
        }

        var last = await orchestrator.TickAsync(procs[0], nowUtc);
        _txtRunOutput.Text =
            $"Check completed at {nowUtc:O}\r\n" +
            $"Action: {last.Action}\r\n" +
            $"Reason: {last.ReasonCode}\r\n" +
            $"FailClosed: {last.FailClosed}\r\n" +
            $"Health: {orchestrator.CurrentHealth.Overall} ({orchestrator.CurrentHealth.StatusCode})";

        RefreshStatus();
        RefreshAuditList();
    }

    private sealed class NoOpProcessInspector : IProcessInspector
    {
        public ProcessInstanceId? InspectLiveInstance(int processId) => null;
        public bool RequestGracefulClose(int processId) => false;
        public bool TerminateSingleProcess(int processId) => false;
    }
}
