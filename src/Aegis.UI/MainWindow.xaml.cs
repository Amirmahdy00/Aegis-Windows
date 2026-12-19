using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Aegis.Core;

namespace Aegis.UI;

public partial class MainWindow : Window
{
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
    private readonly ICollectionView _applicationView;
    private readonly DispatcherTimer _statusPollTimer;

    public MainWindow()
    {
        InitializeComponent();

        _applicationView = CollectionViewSource.GetDefaultView(_applications);
        _applicationView.Filter = MatchesApplicationSearch;
        ApplicationsGrid.ItemsSource = _applicationView;

        LoadProfileSummary();
        RefreshApplicationCatalog();
        RefreshCaptureStatus();

        _statusPollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _statusPollTimer.Tick += (_, _) => RefreshCaptureStatus();
        _statusPollTimer.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _statusPollTimer.Stop();
        base.OnClosed(e);
    }

    private void LoadProfileSummary()
    {
        try
        {
            var settings = AegisSettingsStore.Load();
            ProfileSummaryText.Text = $"{settings.Intensity} • Local processing • Selected applications only";
            AgentStatusText.Text = settings.ProtectionEnabled
                ? "Background monitor starts with Windows and refreshes saved selections automatically."
                : "Protection is currently disabled in local settings.";
        }
        catch (Exception ex)
        {
            ProfileSummaryText.Text = "Settings could not be loaded.";
            AgentStatusText.Text = ex.Message;
        }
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

            var (label, badgeBg, badgeFg) = status.State switch
            {
                CaptureHealthState.Active when !isStale => ("ACTIVE", ActiveBackground, ActiveForeground),
                CaptureHealthState.ProtectedWindow when !isStale => ("PROTECTED", ProtectedBackground, ProtectedForeground),
                CaptureHealthState.QualityWarning when !isStale => ("WARNING", WarningBackground, WarningForeground),
                CaptureHealthState.Recovering => ("RECOVERING", WarningBackground, WarningForeground),
                CaptureHealthState.Suspended => ("PAUSED", InactiveBackground, InactiveForeground),
                CaptureHealthState.Unavailable => ("UNAVAILABLE", ErrorBackground, ErrorForeground),
                _ => ("INACTIVE", InactiveBackground, InactiveForeground)
            };

            CaptureStatusBadgeText.Text = isStale ? "STALE" : label;
            CaptureStatusBadge.Background = isStale ? WarningBackground : badgeBg;
            CaptureStatusBadgeText.Foreground = isStale ? WarningForeground : badgeFg;

            var summaryParts = new List<string> { status.Summary };
            if (!string.IsNullOrWhiteSpace(status.ActiveApplicationName))
                summaryParts.Add($"App: {status.ActiveApplicationName}");
            if (status.CaptureWidth is > 0 && status.CaptureHeight is > 0)
            {
                var dpiPart = status.Dpi is > 0 ? $" @ {status.Dpi} DPI" : string.Empty;
                summaryParts.Add($"{status.CaptureWidth}x{status.CaptureHeight}{dpiPart}");
            }
            if (status.UsingWarpFallback)
                summaryParts.Add("WARP fallback");
            if (isStale)
                summaryParts.Add("Status is stale (Activity Agent may not be running).");

            CaptureStatusText.Text = string.Join(" • ", summaryParts);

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
                metricParts.Add("No capture status reported yet.");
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
            CaptureStatusBadgeText.Text = "ERROR";
            CaptureStatusBadge.Background = ErrorBackground;
            CaptureStatusBadgeText.Foreground = ErrorForeground;
            CaptureStatusText.Text = "Could not read local capture status.";
            CaptureMetricsText.Text = ex.Message;
            CaptureMetricsText.Foreground = ErrorForeground;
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

    private void ApplicationSearchTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        _applicationView.Refresh();
        UpdateCatalogStatus();
    }

    private void RefreshApplicationsButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshApplicationCatalog();
    }

    private void SaveSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var selectedPaths = _applications
                .Where(item => item.IsSelected)
                .Select(item => item.ExecutablePath)
                .ToArray();

            var currentSettings = AegisSettingsStore.Load();
            AegisSettingsStore.Save(currentSettings with
            {
                ProtectedApplicationPaths = selectedPaths
            });

            UpdateCatalogStatus();
            RefreshCaptureStatus();
            AgentStatusText.Text =
                $"Saved {selectedPaths.Length} selected application(s). The background monitor will refresh automatically.";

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
}