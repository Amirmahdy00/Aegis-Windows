using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Aegis.Core;
using Microsoft.Win32;

namespace Aegis.UI;

public partial class MainWindow : Window
{
    private const string RunRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AutoStartValueName = "AegisActivityAgent";

    private static readonly TimeSpan CaptureStatusStaleThreshold = TimeSpan.FromSeconds(15);

    private static readonly SolidColorBrush InactiveBackground = CreateBrush(0x2A, 0x29, 0x40);
    private static readonly SolidColorBrush InactiveForeground = CreateBrush(0x8F, 0x8B, 0xA3);
    private static readonly SolidColorBrush ActiveBackground = CreateBrush(0x13, 0x36, 0x2B);
    private static readonly SolidColorBrush ActiveForeground = CreateBrush(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush ProtectedBackground = CreateBrush(0x16, 0x2C, 0x47);
    private static readonly SolidColorBrush ProtectedForeground = CreateBrush(0x60, 0xA5, 0xFA);
    private static readonly SolidColorBrush WarningBackground = CreateBrush(0x3B, 0x2E, 0x12);
    private static readonly SolidColorBrush WarningForeground = CreateBrush(0xFB, 0xBF, 0x24);
    private static readonly SolidColorBrush ErrorBackground = CreateBrush(0x3F, 0x1A, 0x1D);
    private static readonly SolidColorBrush ErrorForeground = CreateBrush(0xF8, 0x71, 0x71);

    private readonly ObservableCollection<ApplicationEntry> _applications = new();
    private readonly ObservableCollection<ActionLogEntryView> _actionLogEntries = new();
    private readonly ICollectionView _applicationView;
    private readonly DispatcherTimer _statusPollTimer;
    private bool _initializingSettingsUi;

    public MainWindow()
    {
        InitializeComponent();

        _applicationView = CollectionViewSource.GetDefaultView(_applications);
        _applicationView.Filter = MatchesApplicationSearch;
        ApplicationsGrid.ItemsSource = _applicationView;
        ActionsGrid.ItemsSource = _actionLogEntries;

        LoadProtectionSettings();
        LoadAutoStartState();
        RefreshApplicationCatalog();
        RefreshCaptureStatus();
        RefreshActionLog();

        _statusPollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _statusPollTimer.Tick += (_, _) =>
        {
            RefreshCaptureStatus();
            RefreshActionLog();
        };
        _statusPollTimer.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _statusPollTimer.Stop();
        base.OnClosed(e);
    }

    private void LoadProtectionSettings()
    {
        _initializingSettingsUi = true;
        try
        {
            var settings = AegisSettingsStore.Load();
            ProtectionEnabledCheckBox.IsChecked = settings.ProtectionEnabled;
            IntensityComboBox.SelectedIndex = settings.Intensity switch
            {
                ProtectionIntensity.Light => 0,
                ProtectionIntensity.Strict => 2,
                _ => 1
            };

            UpdateProfileCard(settings);
            UpdateIntensityDescription(settings.Intensity);
            UpdateModelLocationStatus();
        }
        catch (Exception ex)
        {
            ProfileBadgeText.Text = "ERROR";
            ProfileBadge.Background = ErrorBackground;
            ProfileBadgeText.Foreground = ErrorForeground;
            ProfileSummaryText.Text = "Settings could not be loaded.";
            AgentStatusText.Text = ex.Message;
        }
        finally
        {
            _initializingSettingsUi = false;
        }
    }

    private void UpdateProfileCard(AegisSettings settings)
    {
        ProfileBadgeText.Text = settings.ProtectionEnabled ? "ENABLED" : "DISABLED";
        ProfileBadge.Background = settings.ProtectionEnabled ? ActiveBackground : InactiveBackground;
        ProfileBadgeText.Foreground = settings.ProtectionEnabled ? ActiveForeground : InactiveForeground;
        ProfileSummaryText.Text =
            $"{settings.Intensity} • {settings.ProtectedApplicationPaths.Length} selected app(s) • Local only";
    }

    private void UpdateIntensityDescription(ProtectionIntensity intensity)
    {
        var policy = ProtectionPolicy.ForIntensity(intensity);
        IntensityDescriptionText.Text =
            $"{policy.Intensity}: {policy.RequiredConsecutiveFrames} consecutive frames, " +
            $"≥{policy.AdultConfidenceThreshold * 100:F0}% confidence, " +
            $"min {policy.MinimumSustainedDuration.TotalSeconds:0.#}s sustained, " +
            $"{policy.CooldownDuration.TotalSeconds:0}s cooldown. Uncertain frames never block.";
    }

    private void UpdateModelLocationStatus()
    {
        var resolvedPath = AiModelLocations.ResolveModelPath();
        ModelLocationStatusText.Text = resolvedPath is not null
            ? $"Local model installed: {AiModelLocations.DefaultModelFileName} (offline ready)."
            : $"Local model not found. Place {AiModelLocations.DefaultModelFileName} in: {AiModelLocations.UserModelPath}";
    }

    private void LoadAutoStartState()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistrySubKey, writable: false);
            var existingValue = key?.GetValue(AutoStartValueName) as string;
            AutoStartCheckBox.IsChecked = !string.IsNullOrWhiteSpace(existingValue);
            AutoStartStatusText.Text = AutoStartCheckBox.IsChecked == true
                ? "Auto-start is enabled for this Windows user (HKCU Run)."
                : "Auto-start is disabled. Uses HKCU Run; no Windows Service required.";
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            AutoStartStatusText.Text = $"Could not read startup setting: {ex.Message}";
        }
    }

    private static string? ResolveActivityAgentPath()
    {
        var sideBySide = Path.Combine(AppContext.BaseDirectory, "Aegis.ActivityAgent.exe");
        if (File.Exists(sideBySide))
            return Path.GetFullPath(sideBySide);

        // Matches Install-Aegis.ps1 layout: Programs\Aegis\UI and Programs\Aegis\ActivityAgent.
        var installedSibling = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "ActivityAgent", "Aegis.ActivityAgent.exe"));
        return File.Exists(installedSibling) ? installedSibling : null;
    }

    private void RefreshCaptureStatus()
    {
        try
        {
            var status = AgentStatusStore.Load();
            var isStale =
                status.UpdatedAtUtc != DateTimeOffset.MinValue &&
                status.State is CaptureHealthState.Active or CaptureHealthState.ProtectedWindow or CaptureHealthState.QualityWarning &&
                DateTimeOffset.UtcNow - status.UpdatedAtUtc > CaptureStatusStaleThreshold;

            var (agentLabel, agentBg, agentFg) = status.State switch
            {
                CaptureHealthState.Active when !isStale => ("ACTIVE", ActiveBackground, ActiveForeground),
                CaptureHealthState.ProtectedWindow when !isStale => ("PROTECTED", ProtectedBackground, ProtectedForeground),
                CaptureHealthState.QualityWarning when !isStale => ("WARNING", WarningBackground, WarningForeground),
                CaptureHealthState.Recovering => ("RECOVERING", WarningBackground, WarningForeground),
                CaptureHealthState.Suspended => ("PAUSED", InactiveBackground, InactiveForeground),
                CaptureHealthState.Unavailable => ("UNAVAILABLE", ErrorBackground, ErrorForeground),
                _ => ("INACTIVE", InactiveBackground, InactiveForeground)
            };

            AgentBadgeText.Text = isStale ? "STALE" : agentLabel;
            AgentBadge.Background = isStale ? WarningBackground : agentBg;
            AgentBadgeText.Foreground = isStale ? WarningForeground : agentFg;

            var summaryParts = new List<string> { status.Summary };
            if (!string.IsNullOrWhiteSpace(status.ActiveApplicationName))
                summaryParts.Add($"App: {status.ActiveApplicationName}");
            if (status.CaptureWidth is > 0 && status.CaptureHeight is > 0)
            {
                var dpiPart = status.Dpi is > 0 ? $" @ {status.Dpi} DPI" : string.Empty;
                summaryParts.Add($"{status.CaptureWidth}x{status.CaptureHeight}{dpiPart}");
            }
            if (status.UsingWarpFallback)
                summaryParts.Add("WARP");
            if (isStale)
                summaryParts.Add("Status stale (agent may not be running).");

            AgentSummaryText.Text = string.Join(" • ", summaryParts);

            var localModelExists = status.IsModelPresent || AiModelLocations.ResolveModelPath() is not null;
            var (aiLabel, aiBg, aiFg, aiSummary) = status.AiEngineState switch
            {
                AiEngineState.Ready => (
                    "READY",
                    ActiveBackground,
                    ActiveForeground,
                    status.AiEngineMessage ?? "Local ONNX model loaded and active."),
                AiEngineState.Loading => (
                    "LOADING",
                    ProtectedBackground,
                    ProtectedForeground,
                    "Loading local ONNX model into memory..."),
                AiEngineState.ModelMissing => (
                    "NO MODEL",
                    WarningBackground,
                    WarningForeground,
                    $"Place {AiModelLocations.DefaultModelFileName} in %LOCALAPPDATA%\\Aegis\\models."),
                AiEngineState.Error => (
                    "ERROR",
                    ErrorBackground,
                    ErrorForeground,
                    status.AiEngineMessage ?? "Local AI engine reported an error."),
                _ => (
                    localModelExists ? "STANDBY" : "NO MODEL",
                    localModelExists ? InactiveBackground : WarningBackground,
                    localModelExists ? InactiveForeground : WarningForeground,
                    localModelExists
                        ? "Model installed; unloaded while idle to save RAM."
                        : $"Model file missing ({AiModelLocations.DefaultModelFileName}).")
            };

            AiBadgeText.Text = aiLabel;
            AiBadge.Background = aiBg;
            AiBadgeText.Foreground = aiFg;
            AiSummaryText.Text = aiSummary;

            var metricParts = new List<string>();
            if (status.UpdatedAtUtc != DateTimeOffset.MinValue)
            {
                metricParts.Add(
                    $"Frames: {status.DeliveredFrames} • Protected: {status.ProtectedFrames} • " +
                    $"Dark/blank: {status.DarkOrBlankFrames} • Transparent: {status.TransparentFrames} • " +
                    $"Dropped: {status.DroppedFrames}");
            }
            else
            {
                metricParts.Add("No capture metrics recorded yet.");
            }

            if (!string.IsNullOrWhiteSpace(status.LastError))
                metricParts.Add($"Last error: {status.LastError}");

            CaptureMetricsText.Text = string.Join(" • ", metricParts);
            CaptureMetricsText.Foreground =
                status.State == CaptureHealthState.Unavailable
                    ? ErrorForeground
                    : !string.IsNullOrWhiteSpace(status.LastError) || isStale
                        ? WarningForeground
                        : InactiveForeground;
        }
        catch (Exception ex)
        {
            AgentBadgeText.Text = "ERROR";
            AgentBadge.Background = ErrorBackground;
            AgentBadgeText.Foreground = ErrorForeground;
            AgentSummaryText.Text = "Could not read local capture status.";
            CaptureMetricsText.Text = ex.Message;
            CaptureMetricsText.Foreground = ErrorForeground;
        }
    }

    private void RefreshActionLog()
    {
        try
        {
            var records = ProtectionActionLogStore.Load();
            _actionLogEntries.Clear();

            foreach (var record in records)
            {
                _actionLogEntries.Add(new ActionLogEntryView(
                    record.OccurredAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                    record.ApplicationName,
                    record.Outcome.ToString(),
                    record.Intensity.ToString(),
                    record.ConsecutiveAdultFrames.ToString(),
                    $"{record.AverageAdultConfidence * 100:F0}%",
                    record.Reason));
            }

            ActionsCountText.Text =
                $"{_actionLogEntries.Count} recorded action(s) • No images, URLs, or window titles are stored.";
        }
        catch (Exception ex)
        {
            ActionsCountText.Text = $"Could not read action log: {ex.Message}";
        }
    }

    private static SolidColorBrush CreateBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private bool MatchesApplicationSearch(object item)
    {
        if (item is not ApplicationEntry application)
            return false;

        return ApplicationSearch.Matches(application, ApplicationSearchTextBox.Text);
    }

    private void RefreshApplicationCatalog()
    {
        try
        {
            var selectedPaths = AegisSettingsStore.Load().ProtectedApplicationPaths
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var current in _applications.Where(item => item.IsSelected))
                selectedPaths.Add(current.ExecutablePath);

            var discovered = ApplicationCatalog.Discover();
            _applications.Clear();

            foreach (var application in discovered)
            {
                application.IsSelected = selectedPaths.Contains(application.ExecutablePath);
                _applications.Add(application);
            }

            _applicationView.Refresh();
            UpdateCatalogStatus();
        }
        catch (Exception ex)
        {
            CatalogStatusText.Text = "Could not read the application catalog.";
            AgentStatusText.Text = $"Settings/catalog error: {ex.Message}";
        }
    }

    private void UpdateCatalogStatus()
    {
        var selectedCount = _applications.Count(item => item.IsSelected);
        var visibleCount = _applicationView.Cast<ApplicationEntry>().Count();
        CatalogStatusText.Text = $"{visibleCount} shown / {_applications.Count} found • {selectedCount} selected";
    }

    private ProtectionIntensity GetSelectedIntensity()
    {
        if (IntensityComboBox.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            Enum.TryParse<ProtectionIntensity>(tag, ignoreCase: true, out var parsed))
        {
            return parsed;
        }

        return ProtectionIntensity.Balanced;
    }

    private void ApplicationSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _applicationView.Refresh();
        UpdateCatalogStatus();
    }

    private void RefreshApplicationsButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshApplicationCatalog();
    }

    private void RefreshActionsButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshActionLog();
    }

    private void IntensityComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializingSettingsUi || IntensityDescriptionText is null)
            return;

        UpdateIntensityDescription(GetSelectedIntensity());
    }

    private void SaveSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var selectedPaths = _applications
                .Where(item => item.IsSelected)
                .Select(item => item.ExecutablePath)
                .ToArray();

            var updatedSettings = AegisSettingsStore.Load() with
            {
                ProtectedApplicationPaths = selectedPaths
            };
            AegisSettingsStore.Save(updatedSettings);

            UpdateProfileCard(AegisSettingsStore.Normalize(updatedSettings));
            UpdateCatalogStatus();
            RefreshCaptureStatus();
            AgentStatusText.Text =
                $"Saved {selectedPaths.Length} selected application(s). The Activity Agent refreshes automatically.";

            MessageBox.Show(
                $"Saved {selectedPaths.Length} selected application(s) locally.",
                "Aegis",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Could not save the selected applications: {ex.Message}",
                "Aegis",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var updatedSettings = AegisSettingsStore.Load() with
            {
                ProtectionEnabled = ProtectionEnabledCheckBox.IsChecked == true,
                Intensity = GetSelectedIntensity()
            };
            AegisSettingsStore.Save(updatedSettings);

            var normalized = AegisSettingsStore.Normalize(updatedSettings);
            UpdateProfileCard(normalized);
            UpdateIntensityDescription(normalized.Intensity);
            RefreshCaptureStatus();
            AgentStatusText.Text =
                $"Saved settings: {(normalized.ProtectionEnabled ? "Enabled" : "Disabled")} • {normalized.Intensity}.";

            MessageBox.Show(
                "Protection settings saved locally.",
                "Aegis",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Could not save protection settings: {ex.Message}",
                "Aegis",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void AutoStartCheckBox_Click(object sender, RoutedEventArgs e)
    {
        var enable = AutoStartCheckBox.IsChecked == true;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunRegistrySubKey, writable: true);
            if (key is null)
                throw new IOException("Could not open HKCU Run registry key.");

            if (enable)
            {
                var agentPath = ResolveActivityAgentPath();
                if (agentPath is null)
                {
                    AutoStartCheckBox.IsChecked = false;
                    AutoStartStatusText.Text =
                        "Aegis.ActivityAgent.exe was not found in this installation; auto-start was not enabled.";
                    return;
                }

                key.SetValue(AutoStartValueName, $"\"{agentPath}\"", RegistryValueKind.String);
                AutoStartStatusText.Text = "Auto-start enabled for this Windows user.";
            }
            else
            {
                key.DeleteValue(AutoStartValueName, throwOnMissingValue: false);
                AutoStartStatusText.Text = "Auto-start disabled for this Windows user.";
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            AutoStartCheckBox.IsChecked = !enable;
            AutoStartStatusText.Text = $"Could not update startup setting: {ex.Message}";
        }
    }

    private sealed record ActionLogEntryView(
        string Timestamp,
        string ApplicationName,
        string Outcome,
        string Intensity,
        string Frames,
        string Confidence,
        string Reason);
}