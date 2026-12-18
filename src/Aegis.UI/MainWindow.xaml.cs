using System.Collections.ObjectModel;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Windows;
using Aegis.Core;

namespace Aegis.UI;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<ApplicationEntry> _applications = new();

    public MainWindow()
    {
        InitializeComponent();

        var profile = ProtectionProfile.Default;
        ProfileSummaryText.Text = $"{profile.Scope} • {profile.Intensity} • {profile.BrowserMode} browser mode";

        ApplicationsGrid.ItemsSource = _applications;
        RefreshApplicationCatalog();
    }

    private void RefreshApplicationCatalog()
    {
        try
        {
            var selectedPaths = ApplicationSelectionStore.Load();
            foreach (var current in _applications.Where(item => item.IsSelected))
                selectedPaths.Add(current.ExecutablePath);

            var discovered = ApplicationCatalog.Discover();
            _applications.Clear();

            foreach (var application in discovered)
            {
                application.IsSelected = selectedPaths.Contains(application.ExecutablePath);
                _applications.Add(application);
            }

            UpdateCatalogStatus();
        }
        catch (Exception)
        {
            CatalogStatusText.Text = "Could not read the application catalog.";
        }
    }

    private void UpdateCatalogStatus()
    {
        var selectedCount = _applications.Count(item => item.IsSelected);
        CatalogStatusText.Text = $"{_applications.Count} found • {selectedCount} selected";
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
                .Select(item => item.ExecutablePath);

            ApplicationSelectionStore.Save(selectedPaths);
            UpdateCatalogStatus();
            MessageBox.Show(
                "Your protected-application selection has been saved on this Windows account.",
                "Aegis",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Could not save the selection: {ex.Message}",
                "Aegis",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void CheckServiceButton_Click(object sender, RoutedEventArgs e)
    {
        CheckServiceButton.IsEnabled = false;
        ServiceStatusText.Text = "Service status: connecting...";

        try
        {
            await using var pipe = new NamedPipeClientStream(
                ".",
                ServiceProtocol.PipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);

            await pipe.ConnectAsync(2000);

            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            using var reader = new StreamReader(pipe);

            await writer.WriteLineAsync(ServiceProtocol.StatusCommand);
            var response = await reader.ReadLineAsync();

            if (string.IsNullOrWhiteSpace(response))
            {
                ServiceStatusText.Text = "Service status: no response";
                return;
            }

            using var document = JsonDocument.Parse(response);
            var root = document.RootElement;
            var ok = root.TryGetProperty("ok", out var okValue) && okValue.GetBoolean();
            var state = root.TryGetProperty("state", out var stateValue)
                ? stateValue.GetString()
                : null;

            ServiceStatusText.Text = ok
                ? $"Service status: {state ?? "Running"}"
                : "Service status: rejected";
        }
        catch (TimeoutException)
        {
            ServiceStatusText.Text = "Service status: unavailable";
        }
        catch (IOException)
        {
            ServiceStatusText.Text = "Service status: unavailable";
        }
        catch (JsonException)
        {
            ServiceStatusText.Text = "Service status: invalid response";
        }
        finally
        {
            CheckServiceButton.IsEnabled = true;
        }
    }
}
