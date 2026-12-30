using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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
    private Icon? _baseAppIcon;
    private Icon? _currentTrayIcon;
    private bool _wasScheduleActiveInSession;
    private bool _isAutoExitingAfterSchedule;
    private DateTimeOffset? _lastHeartbeatUtc;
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

        _baseAppIcon = LoadBaseAppIcon();
        if (_baseAppIcon is not null)
        {
            Icon = (Icon)_baseAppIcon.Clone();
        }

        Controls.Add(_webView);

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Open Aegis-Windows", null, (_, _) => ShowAndActivate());
        trayMenu.Items.Add(_trayStatusItem);
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("Exit", null, (_, _) => Close());

        _currentTrayIcon = CreateTrayIconForState(TrayBadgeState.Inactive);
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
            _baseAppIcon?.Dispose();
            _baseAppIcon = null;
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

    private void SendToast(string message, string level = "info") =>
        SendBridgeMessage("toast", new { message, level });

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
                    PushStateSnapshot();
                    PushTargetsList();
                    PushScheduleList();
                    PushSettingsData();
                    PushPendingList();
                    break;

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

                case "targets.list":
                    PushTargetsList();
                    break;

                case "targets.discover":
                    HandleTargetsDiscover(root);
                    break;

                case "targets.browseExe":
                    HandleTargetsBrowseExe();
                    break;

                case "targets.add":
                    HandleTargetsAdd(root);
                    break;

                case "targets.remove":
                    HandleTargetsRemove(root);
                    break;

                case "targets.toggle":
                    HandleTargetsToggle(root);
                    break;

                case "schedule.list":
                    PushScheduleList();
                    break;

                case "schedule.save":
                    HandleScheduleSave(root);
                    break;

                case "schedule.remove":
                    HandleScheduleRemove(root);
                    break;

                case "settings.get":
                    PushSettingsData();
                    break;

                case "settings.save":
                    HandleSettingsSave(root);
                    break;

                case "settings.reverifyModel":
                    HandleSettingsReverifyModel(root);
                    break;

                case "pending.list":
                    PushPendingList();
                    break;

                case "pending.cancel":
                    HandlePendingCancel(root);
                    break;

                case "pending.apply":
                    HandlePendingApply(root);
                    break;

                case "diagnostics.check":
                    PushDiagnosticsStatus();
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
            SendToast($"Error: {ex.Message}", "error");
        }
    }

    private static string? GetOptionalString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool GetOptionalBool(JsonElement root, string name, bool fallback = false) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? prop.GetBoolean()
            : fallback;

    private static int GetOptionalInt(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val)
            ? val
            : fallback;

    private static double GetOptionalDouble(JsonElement root, string name, double fallback) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var val)
            ? val
            : fallback;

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
            language = JsonConfigStore.NormalizeLanguage(_config.Language),
            timeZoneId = TimeZoneInfo.Local.Id,
            timeZoneDisplayName = TimeZoneInfo.Local.DisplayName,
            configPath = _configPath
        };
    }

    private void PushStateSnapshot() =>
        SendBridgeMessage("state.snapshot", BuildStateSnapshotPayload());

    private void PushTargetsList()
    {
        var items = _config.Targets.Select(t => new
        {
            policyId = t.PolicyId,
            displayName = t.DisplayLabel,
            executablePath = t.NormalizedExecutablePath,
            signerSubjectContains = t.RequiredSignerThumbprint,
            enabled = t.Enabled,
            allowSingleProcessTermination = t.AllowSingleProcessTermination
        }).ToList();

        SendBridgeMessage("targets.list", new { items });
    }

    private void HandleTargetsDiscover(JsonElement root)
    {
        var mode = GetOptionalString(root, "mode") ?? "running";
        var onlyWithWindows = GetOptionalBool(root, "onlyWithWindows", true);

        if (string.Equals(mode, "installed", StringComparison.OrdinalIgnoreCase))
        {
            var installed = InstalledAppsEnumerator.EnumerateInstalledApps()
                .Select(a => new
                {
                    displayName = a.DisplayName,
                    executablePath = a.NormalizedExecutablePath,
                    processId = 0,
                    windowCount = 0,
                    instanceCount = 0,
                    signer = (string?)null
                })
                .ToList();
            SendBridgeMessage("targets.discovered", new { mode = "installed", items = installed });
            return;
        }

        var procs = _processEnumerator.EnumerateAccessibleProcesses();
        var grouped = procs
            .Where(p => !string.IsNullOrWhiteSpace(p.NormalizedPath))
            .GroupBy(p => p.NormalizedPath, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var scored = g.Select(p =>
                {
                    int count;
                    try
                    {
                        count = _windowDiscovery.EnumerateWindowsForProcess(p.ProcessId)
                            .Count(w => w.IsVisible &&
                                        (w.IsMinimized ||
                                         (w.Width == 0 && w.Height == 0) ||
                                         (w.Width >= 100 && w.Height >= 100)));
                    }
                    catch
                    {
                        count = 0;
                    }
                    return (Process: p, Count: count);
                }).ToList();

                var preferred = scored.OrderByDescending(x => x.Count).First().Process;
                var windowCount = scored.Sum(x => x.Count);
                var friendlyName = Path.GetFileNameWithoutExtension(preferred.NormalizedPath);
                return new
                {
                    displayName = string.IsNullOrWhiteSpace(friendlyName)
                        ? preferred.NormalizedPath
                        : friendlyName,
                    executablePath = preferred.NormalizedPath,
                    processId = preferred.ProcessId,
                    windowCount,
                    instanceCount = scored.Count,
                    signer = (string?)null
                };
            })
            .Where(item => !onlyWithWindows || item.windowCount > 0)
            .OrderByDescending(item => item.windowCount)
            .ThenBy(item => item.displayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        SendBridgeMessage("targets.discovered", new { mode = "running", items = grouped });
    }

    private void HandleTargetsBrowseExe()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Select Target Application Executable",
            Filter = "Executable files (*.exe)|*.exe|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            SendBridgeMessage("targets.browsed", new { cancelled = true });
            return;
        }

        SendBridgeMessage("targets.browsed", new
        {
            cancelled = false,
            executablePath = dialog.FileName,
            displayName = Path.GetFileNameWithoutExtension(dialog.FileName)
        });
    }

    private void HandleTargetsAdd(JsonElement root)
    {
        var exePath = GetOptionalString(root, "executablePath")?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            SendToast("Executable path is required.", "warning");
            return;
        }

        var displayName = GetOptionalString(root, "displayName")?.Trim();
        if (string.IsNullOrWhiteSpace(displayName))
            displayName = Path.GetFileNameWithoutExtension(exePath);

        var signer = GetOptionalString(root, "signerSubjectContains")?.Trim();
        if (string.IsNullOrWhiteSpace(signer))
            signer = null;

        var allowSingleTerminate = GetOptionalBool(root, "allowSingleProcessTermination", false);
        if (allowSingleTerminate)
        {
            var confirm = MessageBox.Show(
                $"Enable single-process termination for '{displayName}'?\n\n" +
                "Graceful close is always attempted first. Enabling this option allows terminating only the matched single process (never a process tree) if graceful close fails.",
                "Aegis-Windows — Opt-in Termination Confirmation",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (confirm != DialogResult.Yes)
            {
                allowSingleTerminate = false;
                SendBridgeMessage("targets.resetSingleTerminate", new { checkedState = false });
            }
        }

        var normalizedPath = PathNormalizer.NormalizeExecutablePath(exePath);
        if (string.IsNullOrWhiteSpace(normalizedPath))
        {
            SendToast("Executable path is invalid.", "warning");
            return;
        }

        if (_config.Targets.Any(t => string.Equals(
                PathNormalizer.NormalizeExecutablePath(t.NormalizedExecutablePath),
                normalizedPath,
                StringComparison.OrdinalIgnoreCase)))
        {
            SendToast($"'{displayName}' is already in saved targets.", "warning");
            return;
        }

        var baseSlug = new string(Path.GetFileNameWithoutExtension(normalizedPath)
            .ToLowerInvariant()
            .Where(c => char.IsLetterOrDigit(c) || c == '-')
            .ToArray());
        if (string.IsNullOrWhiteSpace(baseSlug))
            baseSlug = "target";
        var pathHash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath));
        var hashSuffix = Convert.ToHexString(pathHash, 0, 4).ToLowerInvariant();
        var policyId = $"{baseSlug}-{hashSuffix}";

        var policy = new TargetPolicy(
            PolicyId: policyId,
            DisplayLabel: displayName,
            NormalizedExecutablePath: normalizedPath,
            RequiredSignerThumbprint: signer,
            Enabled: true,
            AllowSingleProcessTermination: allowSingleTerminate);

        var updatedTargets = new List<TargetPolicy>(_config.Targets) { policy };
        var updated = _config with { Targets = updatedTargets };

        var validationError = JsonConfigStore.Validate(updated);
        if (validationError is not null)
        {
            SendToast($"Target validation failed: {validationError}", "error");
            return;
        }

        _config = updated;
        _configStore.Save(_config);
        AppendSessionLog($"TARGET-ADD: Added {policy.PolicyId} ({policy.NormalizedExecutablePath}).");
        PushTargetsList();
        PushStateSnapshot();
        SendToast($"Added target: {policy.DisplayLabel}");
    }

    private void HandleTargetsRemove(JsonElement root)
    {
        var policyId = GetOptionalString(root, "policyId")?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(policyId))
        {
            SendToast("No target selected to remove.", "warning");
            return;
        }

        if (!EnforceTamperGuard(TamperSensitiveAction.RemoveTarget, $"Remove target '{policyId}'"))
            return;

        var remaining = _config.Targets
            .Where(t => !string.Equals(t.PolicyId, policyId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (remaining.Count == _config.Targets.Count)
        {
            SendToast($"Target '{policyId}' not found.", "warning");
            return;
        }

        _config = _config with { Targets = remaining };
        _configStore.Save(_config);
        AppendSessionLog($"TARGET-REMOVE: Removed {policyId}.");
        PushTargetsList();
        PushStateSnapshot();
        SendToast($"Removed target: {policyId}");
    }

    private void HandleTargetsToggle(JsonElement root)
    {
        var policyId = GetOptionalString(root, "policyId")?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(policyId))
        {
            SendToast("No target selected to toggle.", "warning");
            return;
        }

        var existing = _config.Targets
            .FirstOrDefault(t => string.Equals(t.PolicyId, policyId, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            SendToast($"Target '{policyId}' not found.", "warning");
            return;
        }

        var nextEnabled = root.TryGetProperty("enabled", out var enabledProp) &&
                          enabledProp.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? enabledProp.GetBoolean()
            : !existing.Enabled;

        if (existing.Enabled && !nextEnabled)
        {
            if (!EnforceTamperGuard(TamperSensitiveAction.DisableProtection, $"Disable target '{policyId}'"))
                return;
        }

        var updatedTargets = _config.Targets
            .Select(t => string.Equals(t.PolicyId, policyId, StringComparison.OrdinalIgnoreCase)
                ? t with { Enabled = nextEnabled }
                : t)
            .ToList();

        var updated = _config with { Targets = updatedTargets };
        var validationError = JsonConfigStore.Validate(updated);
        if (validationError is not null)
        {
            SendToast($"Target validation failed: {validationError}", "error");
            return;
        }

        _config = updated;
        _configStore.Save(_config);
        AppendSessionLog($"TARGET-TOGGLE: {(nextEnabled ? "Enabled" : "Disabled")} {policyId}.");
        PushTargetsList();
        PushStateSnapshot();
        SendToast($"{(nextEnabled ? "Enabled" : "Disabled")} target: {existing.DisplayLabel}");
    }

    private void PushScheduleList()
    {
        var items = _config.ScheduleWindows.Select(w => new
        {
            windowId = w.WindowId,
            startLocal = w.StartLocal,
            endLocal = w.EndLocal,
            startDate = w.StartDate,
            endDate = w.EndDate,
            daysOfWeek = w.DaysOfWeek.Select(d => d.ToString()).ToList(),
            enabled = w.Enabled,
            timeZoneId = TimeZoneInfo.Local.Id
        }).ToList();

        SendBridgeMessage("schedule.list", new
        {
            timeZoneId = TimeZoneInfo.Local.Id,
            timeZoneDisplayName = TimeZoneInfo.Local.DisplayName,
            items
        });
    }

    private void HandleScheduleSave(JsonElement root)
    {
        var windowId = GetOptionalString(root, "windowId")?.Trim() ?? string.Empty;
        var startLocal = GetOptionalString(root, "startLocal")?.Trim() ?? string.Empty;
        var endLocal = GetOptionalString(root, "endLocal")?.Trim() ?? string.Empty;
        var startDate = GetOptionalString(root, "startDate")?.Trim();
        var endDate = GetOptionalString(root, "endDate")?.Trim();
        var enabled = GetOptionalBool(root, "enabled", true);

        if (string.IsNullOrWhiteSpace(startDate)) startDate = null;
        if (string.IsNullOrWhiteSpace(endDate)) endDate = null;

        var days = new List<DayOfWeek>();
        if (root.TryGetProperty("daysOfWeek", out var daysProp) && daysProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var elem in daysProp.EnumerateArray())
            {
                if (elem.ValueKind == JsonValueKind.String && Enum.TryParse<DayOfWeek>(elem.GetString(), ignoreCase: true, out var dow))
                {
                    if (!days.Contains(dow))
                        days.Add(dow);
                }
            }
        }

        if (string.IsNullOrWhiteSpace(windowId) || string.IsNullOrWhiteSpace(startLocal) || string.IsNullOrWhiteSpace(endLocal) || days.Count == 0)
        {
            SendToast("Window ID, start/end times, and at least one day are required.", "warning");
            return;
        }

        var candidate = new ScheduleWindowConfig(
            WindowId: windowId,
            StartLocal: startLocal,
            EndLocal: endLocal,
            DaysOfWeek: days,
            TimeZoneId: TimeZoneInfo.Local.Id,
            Enabled: enabled,
            StartDate: startDate,
            EndDate: endDate);

        var updatedWindows = _config.ScheduleWindows
            .Where(w => !string.Equals(w.WindowId, windowId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        updatedWindows.Add(candidate);

        bool isLoosening;
        try
        {
            var currentDomain = _config.ScheduleWindows.Select(w => w.ToDomainWindow()).ToList();
            var proposedDomain = updatedWindows.Select(w => w.ToDomainWindow()).ToList();
            isLoosening = TamperGuard.IsScheduleLoosening(currentDomain, proposedDomain);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            SendToast($"Schedule validation failed: {ex.Message}", "error");
            return;
        }

        if (isLoosening)
        {
            if (!EnforceTamperGuard(TamperSensitiveAction.LoosenSchedule, $"Loosen schedule window '{windowId}'"))
                return;
        }

        var updated = _config with { ScheduleWindows = updatedWindows };
        var validationError = JsonConfigStore.Validate(updated);
        if (validationError is not null)
        {
            SendToast($"Schedule validation failed: {validationError}", "error");
            return;
        }

        _config = updated;
        _configStore.Save(_config);
        AppendSessionLog($"SCHEDULE-SAVE: Saved window '{windowId}' ({startLocal}-{endLocal}).");
        if (_monitoringHost is { IsRunning: true })
            _ = ReloadRunningMonitoringForScheduleChangeAsync();
        PushScheduleList();
        PushStateSnapshot();
        SendToast($"Saved schedule window: {windowId}");
    }

    private void HandleScheduleRemove(JsonElement root)
    {
        var windowId = GetOptionalString(root, "windowId")?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(windowId))
        {
            SendToast("Select a schedule window to remove.", "warning");
            return;
        }

        if (!EnforceTamperGuard(TamperSensitiveAction.LoosenSchedule, $"Remove schedule window '{windowId}'"))
            return;

        var remaining = _config.ScheduleWindows
            .Where(w => !string.Equals(w.WindowId, windowId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (remaining.Count == _config.ScheduleWindows.Count)
        {
            SendToast($"Window '{windowId}' not found.", "warning");
            return;
        }

        _config = _config with { ScheduleWindows = remaining };
        _configStore.Save(_config);
        if (_monitoringHost is { IsRunning: true })
            _ = ReloadRunningMonitoringForScheduleChangeAsync();
        AppendSessionLog($"SCHEDULE-REMOVE: Removed window '{windowId}'.");
        PushScheduleList();
        PushStateSnapshot();
        SendToast($"Removed schedule window: {windowId}");
    }

    private void PushSettingsData()
    {
        SendBridgeMessage("settings.data", new
        {
            positiveThreshold = _config.PositiveThresholdPlaceholder,
            confirmationCount = _config.ConfirmationCountPlaceholder,
            gracePeriodMs = _config.GracePeriodMsPlaceholder,
            maxFrameAgeMs = _config.MaxFrameAgeMsPlaceholder,
            queueCapacity = _config.QueueCapacityPlaceholder,
            cpuThreadLimit = _config.CpuThreadLimitPlaceholder,
            auditRetentionDays = _config.AuditRetentionDaysPlaceholder,
            auditMaxEntries = _config.AuditMaxEntriesPlaceholder,
            modelManifestPath = _config.ModelManifestPath ?? string.Empty,
            startWithWindows = _config.StartWithWindows,
            language = JsonConfigStore.NormalizeLanguage(_config.Language),
            detectionSettingsLocked = IsDetectionSettingsLocked(),
            modelReady = _classifier.IsModelReady,
            modelStatusReason = _classifier.StatusReason,
            modelSource = string.IsNullOrWhiteSpace(_config.ModelManifestPath) ? "bundled" : "configured"
        });
    }

    private static bool TryReadRequiredDouble(JsonElement root, string name, double fallback, out double value, out string? error)
    {
        error = null;
        if (!root.TryGetProperty(name, out var prop))
        {
            value = fallback;
            return true;
        }
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var parsed) && double.IsFinite(parsed))
        {
            value = parsed;
            return true;
        }
        value = fallback;
        error = $"Field '{name}' must be a valid finite number.";
        return false;
    }

    private static bool TryReadRequiredInt(JsonElement root, string name, int fallback, out int value, out string? error)
    {
        error = null;
        if (!root.TryGetProperty(name, out var prop))
        {
            value = fallback;
            return true;
        }
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var parsed))
        {
            value = parsed;
            return true;
        }
        value = fallback;
        error = $"Field '{name}' must be a valid whole number.";
        return false;
    }

    private void HandleSettingsSave(JsonElement root)
    {
        var manifest = root.TryGetProperty("modelManifestPath", out var manifestProp)
            ? (manifestProp.ValueKind == JsonValueKind.String ? manifestProp.GetString()?.Trim() : null)
            : _config.ModelManifestPath;
        if (string.IsNullOrWhiteSpace(manifest))
            manifest = null;

        if (!TryReadRequiredDouble(root, "positiveThreshold", _config.PositiveThresholdPlaceholder, out var threshold, out var numErr) ||
            !TryReadRequiredInt(root, "confirmationCount", _config.ConfirmationCountPlaceholder, out var confirmCount, out numErr) ||
            !TryReadRequiredInt(root, "gracePeriodMs", _config.GracePeriodMsPlaceholder, out var graceMs, out numErr) ||
            !TryReadRequiredInt(root, "maxFrameAgeMs", _config.MaxFrameAgeMsPlaceholder, out var maxFrameAgeMs, out numErr) ||
            !TryReadRequiredInt(root, "queueCapacity", _config.QueueCapacityPlaceholder, out var queueCap, out numErr) ||
            !TryReadRequiredInt(root, "cpuThreadLimit", _config.CpuThreadLimitPlaceholder, out var cpuThreads, out numErr) ||
            !TryReadRequiredInt(root, "auditRetentionDays", _config.AuditRetentionDaysPlaceholder, out var auditDays, out numErr) ||
            !TryReadRequiredInt(root, "auditMaxEntries", _config.AuditMaxEntriesPlaceholder, out var auditMax, out numErr))
        {
            SendToast($"Settings validation failed: {numErr}", "error");
            PushSettingsData();
            return;
        }

        var updated = _config with
        {
            PositiveThresholdPlaceholder = threshold,
            ConfirmationCountPlaceholder = confirmCount,
            GracePeriodMsPlaceholder = graceMs,
            MaxFrameAgeMsPlaceholder = maxFrameAgeMs,
            QueueCapacityPlaceholder = queueCap,
            CpuThreadLimitPlaceholder = cpuThreads,
            AuditRetentionDaysPlaceholder = auditDays,
            AuditMaxEntriesPlaceholder = auditMax,
            ModelManifestPath = manifest,
            StartWithWindows = GetOptionalBool(root, "startWithWindows", _config.StartWithWindows),
            Language = JsonConfigStore.NormalizeLanguage(GetOptionalString(root, "language") ?? _config.Language)
        };

        if (HasDetectionSettingsChanged(updated))
        {
            if (IsDetectionSettingsLocked())
            {
                SendToast("Detection settings are locked while monitoring or a schedule window is active.", "warning");
                PushSettingsData();
                return;
            }

            if (!EnforceTamperGuard(TamperSensitiveAction.ModifySettings, "Modify detection settings"))
            {
                PushSettingsData();
                return;
            }
        }

        var validationError = JsonConfigStore.Validate(updated);
        if (validationError is not null)
        {
            SendToast($"Settings validation failed: {validationError}", "error");
            return;
        }

        var startupChanged = updated.StartWithWindows != _config.StartWithWindows;
        var detectionChanged = HasDetectionSettingsChanged(updated);
        var startupRegistrationFailed = false;

        if (startupChanged && _startupHelper.IsSupported)
        {
            try
            {
                var exePath = Environment.ProcessPath ?? Application.ExecutablePath;
                _startupHelper.SetEnabled(StartupRegistrationHelper.DefaultEntryName, exePath, updated.StartWithWindows, "--autostart");
            }
            catch (Exception ex)
            {
                startupRegistrationFailed = true;
                updated = updated with { StartWithWindows = _config.StartWithWindows };
                AppendSessionLog($"STARTUP-REG-ERROR: {ex.Message}");
                SendToast($"Startup registration failed; keeping previous Start with Windows setting: {ex.Message}", "warning");
            }
        }
        else if (startupChanged)
        {
            AppendSessionLog("STARTUP-REG: Skipped startup registration (not supported on this platform).");
        }

        _config = updated;
        _configStore.Save(_config);

        if (detectionChanged)
            ReloadClassifier();

        AppendSessionLog("SETTINGS-SAVE: Configuration saved locally.");
        PushSettingsData();
        PushStateSnapshot();
        if (!startupRegistrationFailed)
            SendToast("Settings saved locally.");
    }

    private void HandleSettingsReverifyModel(JsonElement root)
    {
        if (IsDetectionSettingsLocked())
        {
            SendToast("Cannot re-verify or change the model manifest while monitoring or a schedule window is active.", "warning");
            PushSettingsData();
            return;
        }

        if (!EnforceTamperGuard(TamperSensitiveAction.ModifySettings, "Re-verify model manifest"))
        {
            PushSettingsData();
            return;
        }

        var manifest = GetOptionalString(root, "modelManifestPath")?.Trim();
        if (string.IsNullOrWhiteSpace(manifest))
            manifest = null;

        var updated = _config with { ModelManifestPath = manifest };
        var validationError = JsonConfigStore.Validate(updated);
        if (validationError is not null)
        {
            SendToast($"Manifest validation failed: {validationError}", "error");
            PushSettingsData();
            return;
        }

        _config = updated;
        ReloadClassifier();
        _configStore.Save(_config);
        PushSettingsData();
        PushStateSnapshot();
        SendToast(_classifier.IsModelReady
            ? $"Model verified ({_classifier.StatusReason})"
            : $"Model not ready ({_classifier.StatusReason})", _classifier.IsModelReady ? "info" : "warning");
    }

    private void PushPendingList()
    {
        var (isValid, state, _) = _tamperStateStore.Load();
        var nowUtc = DateTimeOffset.UtcNow;

        var items = isValid && state is not null
            ? state.PendingChanges.Select(p => new
            {
                requestId = p.ChangeId.ToString("N"),
                action = p.Action.ToString(),
                targetId = p.TargetId,
                requestedUtc = p.RequestedAtUtc.ToString("u", CultureInfo.InvariantCulture),
                eligibleUtc = p.AppliesAtUtc.ToString("u", CultureInfo.InvariantCulture),
                isReady = nowUtc >= p.AppliesAtUtc,
                status = nowUtc >= p.AppliesAtUtc ? "Ready" : "Cooldown"
            }).ToList()
            : [];

        SendBridgeMessage("pending.list", new { items });
    }

    private static bool MatchesPendingChangeId(Guid changeId, string requestId) =>
        string.Equals(changeId.ToString("N"), requestId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(changeId.ToString(), requestId, StringComparison.OrdinalIgnoreCase) ||
        changeId.ToString("N").StartsWith(requestId, StringComparison.OrdinalIgnoreCase);

    private void HandlePendingCancel(JsonElement root)
    {
        var requestId = GetOptionalString(root, "requestId")?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(requestId))
        {
            SendToast("No pending request selected.", "warning");
            return;
        }

        var (isValid, state, _) = _tamperStateStore.Load();
        if (!isValid || state is null)
        {
            SendToast("Tamper guard state unavailable.", "warning");
            return;
        }

        var remaining = state.PendingChanges
            .Where(p => !MatchesPendingChangeId(p.ChangeId, requestId))
            .ToList();

        if (remaining.Count == state.PendingChanges.Count)
        {
            SendToast($"Pending request '{requestId}' not found.", "warning");
            return;
        }

        _tamperStateStore.Save(state with { PendingChanges = remaining });
        AppendSessionLog($"PENDING-CANCEL: Cancelled request {requestId}.");
        PushPendingList();
        PushStateSnapshot();
        SendToast($"Cancelled pending request: {requestId}");
    }

    private async void HandlePendingApply(JsonElement root)
    {
        var requestId = GetOptionalString(root, "requestId")?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(requestId))
        {
            SendToast("No pending request selected.", "warning");
            return;
        }

        var (isValid, state, _) = _tamperStateStore.Load();
        if (!isValid || state is null)
        {
            SendToast("Tamper guard state unavailable.", "warning");
            return;
        }

        var target = state.PendingChanges
            .FirstOrDefault(p => MatchesPendingChangeId(p.ChangeId, requestId));
        if (target is null)
        {
            SendToast($"Pending request '{requestId}' not found.", "warning");
            return;
        }

        var nowUtc = DateTimeOffset.UtcNow;
        if (nowUtc < target.AppliesAtUtc)
        {
            SendToast($"Request '{requestId}' is still in cooldown until {target.AppliesAtUtc.ToString("u", CultureInfo.InvariantCulture)}.", "warning");
            return;
        }

        if (EvaluateScheduleActiveNow())
        {
            SendToast($"Request '{requestId}' cooldown elapsed, waiting for active schedule window to end.", "warning");
            return;
        }

        // Fail closed: apply the requested policy/config change BEFORE removing from PendingChanges.
        var (applied, applyError) = await ApplyPendingPolicyChangeAsync(target);
        if (!applied)
        {
            var errMsg = $"Failed to apply pending request '{requestId}': {applyError}";
            AppendSessionLog($"PENDING-APPLY-FAILED: {errMsg}");
            SendToast(errMsg, "error");
            return;
        }

        var remaining = state.PendingChanges
            .Where(p => !MatchesPendingChangeId(p.ChangeId, requestId))
            .ToList();
        _tamperStateStore.Save(state with { PendingChanges = remaining, UpdatedAtUtc = nowUtc });
        AppendSessionLog($"PENDING-APPLY: Applied request {requestId} ({target.Action}).");
        PushTargetsList();
        PushScheduleList();
        PushSettingsData();
        PushPendingList();
        PushStateSnapshot();
        SendToast($"Applied ready request: {requestId}");
    }

    private async Task<(bool Success, string? Error)> ApplyPendingPolicyChangeAsync(PendingPolicyChange change)
    {
        try
        {
            switch (change.Action)
            {
                case TamperSensitiveAction.RemoveTarget:
                {
                    if (string.IsNullOrWhiteSpace(change.TargetId))
                        return (false, "Missing target policy ID.");

                    var remaining = _config.Targets
                        .Where(t => !string.Equals(t.PolicyId, change.TargetId, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (remaining.Count == _config.Targets.Count)
                        return (false, $"Target '{change.TargetId}' not found.");

                    var updated = _config with { Targets = remaining };
                    var validationError = JsonConfigStore.Validate(updated);
                    if (validationError is not null)
                        return (false, validationError);

                    _config = updated;
                    _configStore.Save(_config);
                    return (true, null);
                }

                case TamperSensitiveAction.LoosenSchedule:
                {
                    if (!string.IsNullOrWhiteSpace(change.PayloadJson))
                    {
                        var window = JsonSerializer.Deserialize<ScheduleWindowConfig>(change.PayloadJson, new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true
                        });
                        if (window is null)
                            return (false, "Schedule payload deserialized to null.");

                        var updatedWindows = _config.ScheduleWindows
                            .Where(w => !string.Equals(w.WindowId, window.WindowId, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        updatedWindows.Add(window);

                        var updated = _config with { ScheduleWindows = updatedWindows };
                        var validationError = JsonConfigStore.Validate(updated);
                        if (validationError is not null)
                            return (false, validationError);

                        _config = updated;
                        _configStore.Save(_config);
                        return (true, null);
                    }

                    if (!string.IsNullOrWhiteSpace(change.TargetId))
                    {
                        var remaining = _config.ScheduleWindows
                            .Where(w => !string.Equals(w.WindowId, change.TargetId, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        if (remaining.Count == _config.ScheduleWindows.Count)
                            return (false, $"Schedule window '{change.TargetId}' not found.");

                        var updated = _config with { ScheduleWindows = remaining };
                        var validationError = JsonConfigStore.Validate(updated);
                        if (validationError is not null)
                            return (false, validationError);

                        _config = updated;
                        _configStore.Save(_config);
                        return (true, null);
                    }

                    return (false, "Missing schedule payload or window ID.");
                }

                case TamperSensitiveAction.ModifySettings:
                {
                    if (string.IsNullOrWhiteSpace(change.PayloadJson))
                        return (false, "Missing settings payload.");

                    using var doc = JsonDocument.Parse(change.PayloadJson);
                    var payload = doc.RootElement;
                    if (payload.ValueKind != JsonValueKind.Object)
                        return (false, "Settings payload must be a JSON object.");

                    var manifest = payload.TryGetProperty("modelManifestPath", out var manifestProp)
                        ? (manifestProp.ValueKind == JsonValueKind.String ? manifestProp.GetString()?.Trim() : null)
                        : _config.ModelManifestPath;
                    if (string.IsNullOrWhiteSpace(manifest))
                        manifest = null;

                    var updated = _config with
                    {
                        PositiveThresholdPlaceholder = GetOptionalDouble(payload, "positiveThreshold",
                            GetOptionalDouble(payload, "PositiveThresholdPlaceholder", _config.PositiveThresholdPlaceholder)),
                        ConfirmationCountPlaceholder = GetOptionalInt(payload, "confirmationCount",
                            GetOptionalInt(payload, "ConfirmationCountPlaceholder", _config.ConfirmationCountPlaceholder)),
                        GracePeriodMsPlaceholder = GetOptionalInt(payload, "gracePeriodMs",
                            GetOptionalInt(payload, "GracePeriodMsPlaceholder", _config.GracePeriodMsPlaceholder)),
                        MaxFrameAgeMsPlaceholder = GetOptionalInt(payload, "maxFrameAgeMs",
                            GetOptionalInt(payload, "MaxFrameAgeMsPlaceholder", _config.MaxFrameAgeMsPlaceholder)),
                        QueueCapacityPlaceholder = GetOptionalInt(payload, "queueCapacity",
                            GetOptionalInt(payload, "QueueCapacityPlaceholder", _config.QueueCapacityPlaceholder)),
                        CpuThreadLimitPlaceholder = GetOptionalInt(payload, "cpuThreadLimit",
                            GetOptionalInt(payload, "CpuThreadLimitPlaceholder", _config.CpuThreadLimitPlaceholder)),
                        AuditRetentionDaysPlaceholder = GetOptionalInt(payload, "auditRetentionDays",
                            GetOptionalInt(payload, "AuditRetentionDaysPlaceholder", _config.AuditRetentionDaysPlaceholder)),
                        AuditMaxEntriesPlaceholder = GetOptionalInt(payload, "auditMaxEntries",
                            GetOptionalInt(payload, "AuditMaxEntriesPlaceholder", _config.AuditMaxEntriesPlaceholder)),
                        ModelManifestPath = manifest,
                        StartWithWindows = GetOptionalBool(payload, "startWithWindows",
                            GetOptionalBool(payload, "StartWithWindows", _config.StartWithWindows))
                    };

                    var validationError = JsonConfigStore.Validate(updated);
                    if (validationError is not null)
                        return (false, validationError);

                    var startupChanged = updated.StartWithWindows != _config.StartWithWindows;
                    var detectionChanged = HasDetectionSettingsChanged(updated);

                    _config = updated;
                    _configStore.Save(_config);

                    if (startupChanged && _startupHelper.IsSupported)
                    {
                        var exePath = Environment.ProcessPath ?? Application.ExecutablePath;
                        _startupHelper.SetEnabled(StartupRegistrationHelper.DefaultEntryName, exePath, _config.StartWithWindows, "--autostart");
                    }

                    if (detectionChanged)
                        ReloadClassifier();

                    return (true, null);
                }

                case TamperSensitiveAction.DisableProtection:
                {
                    if (!string.IsNullOrWhiteSpace(change.TargetId))
                    {
                        var found = _config.Targets.Any(t => string.Equals(t.PolicyId, change.TargetId, StringComparison.OrdinalIgnoreCase));
                        if (!found)
                            return (false, $"Target '{change.TargetId}' not found.");

                        var updatedTargets = _config.Targets
                            .Select(t => string.Equals(t.PolicyId, change.TargetId, StringComparison.OrdinalIgnoreCase)
                                ? t with { Enabled = false }
                                : t)
                            .ToList();
                        var updated = _config with { Targets = updatedTargets };
                        var validationError = JsonConfigStore.Validate(updated);
                        if (validationError is not null)
                            return (false, validationError);

                        _config = updated;
                        _configStore.Save(_config);
                        return (true, null);
                    }

                    if (_monitoringHost is not null)
                    {
                        await _monitoringHost.StopAsync();
                        _monitoringHost = null;
                        UpdateTrayBadge(TrayBadgeState.Inactive, "Aegis-Windows (Inactive — Fail-Closed)");
                    }

                    return (true, null);
                }

                case TamperSensitiveAction.PauseMonitoring:
                {
                    if (_monitoringHost is not null)
                    {
                        await _monitoringHost.StopAsync();
                        _monitoringHost = null;
                    }

                    UpdateTrayBadge(TrayBadgeState.Inactive, "Aegis-Windows (Inactive — Fail-Closed)");
                    return (true, null);
                }

                case TamperSensitiveAction.ExitApplication:
                {
                    BeginInvoke(() =>
                    {
                        _isAutoExitingAfterSchedule = true;
                        Close();
                    });
                    return (true, null);
                }

                default:
                    return (false, $"Unsupported pending action '{change.Action}'.");
            }
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return (false, ex.Message);
        }
    }

    private void PushDiagnosticsStatus()
    {
        var (tamperValid, _, tamperReason) = _tamperStateStore.Load();
        var scheduleActive = EvaluateScheduleActiveNow();
        string heartbeatStatus;
        long? heartbeatAgeMs = null;

        if (_lastHeartbeatUtc is DateTimeOffset hb)
        {
            var age = DateTimeOffset.UtcNow - hb;
            heartbeatAgeMs = (long)Math.Max(0, age.TotalMilliseconds);
            heartbeatStatus = $"Last heartbeat {hb.ToLocalTime():HH:mm:ss} ({heartbeatAgeMs / 1000.0:F1}s ago)";
        }
        else
        {
            heartbeatStatus = _monitoringHost is { IsRunning: true }
                ? "Monitoring starting — awaiting first tick"
                : "Idle — no heartbeat recorded in session";
        }

        SendBridgeMessage("diagnostics.status", new
        {
            heartbeatStatus,
            heartbeatAgeMs,
            tamperValid,
            tamperReason,
            scheduleActive,
            localOnly = true
        });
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

    private static Icon? LoadBaseAppIcon()
    {
        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "aegis.ico");
            if (File.Exists(icoPath))
                return new Icon(icoPath);
        }
        catch
        {
            // Fall back to associated executable icon or generated shield icon.
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                return Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
                // Fall back to generated shield icon.
            }
        }

        return null;
    }

    private Icon CreateTrayIconForState(TrayBadgeState state)
    {
        if (state == TrayBadgeState.Inactive && _baseAppIcon is not null)
        {
            try
            {
                return (Icon)_baseAppIcon.Clone();
            }
            catch
            {
                // Fall back to generated shield icon.
            }
        }

        return TrayIconFactory.CreateShieldIcon(state);
    }

    private void UpdateTrayBadge(TrayBadgeState state, string text)
    {
        if (IsDisposed) return;

        var nextIcon = CreateTrayIconForState(state);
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

        var eval = BuildScheduleEngine().Evaluate(DateTimeOffset.UtcNow);
        var scheduleActiveNow = eval.IsActive;
        _wasScheduleActiveInSession = scheduleActiveNow;
        _isAutoExitingAfterSchedule = false;

        try
        {
            var nowUtc = DateTimeOffset.UtcNow;
            _heartbeatStore.Write(new AgentHeartbeat(
                ProcessId: Environment.ProcessId,
                LastHeartbeatUtc: nowUtc,
                ScheduleActive: scheduleActiveNow,
                ActiveWindowId: eval.ActiveWindowId,
                Version: "lite"));
            _lastHeartbeatUtc = nowUtc;
        }
        catch
        {
            // Best-effort initial heartbeat; MonitoringHost continues refreshing every tick.
        }

        if (!scheduleActiveNow)
        {
            var standbyMsg = $"Monitoring loop started in standby — schedule is not active right now ({eval.ReasonCode}).";
            AppendSessionLog($"SCHEDULE-STANDBY: {standbyMsg}");
            SendToast(standbyMsg, "warning");
        }

        var state = _classifier.IsModelReady ? TrayBadgeState.ActiveHealthy : TrayBadgeState.DegradedFailClosed;
        var label = !_classifier.IsModelReady
            ? "Active (Fail-Closed)"
            : scheduleActiveNow
                ? "Active"
                : $"Waiting ({eval.ReasonCode})";
        UpdateTrayBadge(state, $"Aegis-Windows ({label})");
        PushStateSnapshot();
    }

    private async Task ReloadRunningMonitoringForScheduleChangeAsync()
    {
        if (_monitoringHost is not { IsRunning: true })
            return;

        var host = _monitoringHost;
        _monitoringHost = null;
        try
        {
            await host.StopAsync();
        }
        catch
        {
            // Best-effort stop before restarting with the updated schedule.
        }

        StartMonitoring();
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
            var nowUtc = DateTimeOffset.UtcNow;
            _heartbeatStore.Write(new AgentHeartbeat(
                ProcessId: Environment.ProcessId,
                LastHeartbeatUtc: nowUtc,
                ScheduleActive: false,
                ActiveWindowId: null,
                Version: "lite"));
            _lastHeartbeatUtc = nowUtc;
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

                _lastHeartbeatUtc = snapshot.LastTickUtc;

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
        if (selected.Count == 0)
        {
            var noMatchMsg = $"Check completed at {nowUtc:O}\r\nNo running target processes matched.";
            AppendSessionLog(noMatchMsg);
            SendBridgeMessage("monitoring.singleCheck", new { output = noMatchMsg });
            return;
        }

        last = await orchestrator.TickAsync(selected[0], nowUtc);
        for (var i = 1; i < selected.Count && last.Action == EnforcementAction.None; i++)
        {
            last = await orchestrator.TickAsync(selected[i], nowUtc);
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
            : $"n/a (threshold: {telemetry?.Threshold.ToString("F2", CultureInfo.InvariantCulture) ?? "n/a"})";
        var confirmText = telemetry is not null
            ? $"{telemetry.ConsecutivePositives}/{telemetry.ConfirmationCount}"
            : "0/0";
        var targetText = telemetry?.MatchedPolicyId is not null
            ? $"{telemetry.MatchedPolicyId} (PID {telemetry.MatchedProcessId?.ToString(CultureInfo.InvariantCulture) ?? "?"}) — {telemetry.EnforcementMode}"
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
