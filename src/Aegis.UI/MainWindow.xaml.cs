using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using Aegis.Core;

namespace Aegis.UI;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<ApplicationEntry> _applications = new();
    private readonly ICollectionView _applicationView;

    public MainWindow()
    {
        InitializeComponent();

        _applicationView = CollectionViewSource.GetDefaultView(_applications);
        _applicationView.Filter = MatchesApplicationSearch;
        ApplicationsGrid.ItemsSource = _applicationView;

        LoadProfileSummary();
        RefreshApplicationCatalog();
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
