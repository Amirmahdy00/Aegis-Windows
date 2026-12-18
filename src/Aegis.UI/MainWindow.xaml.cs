using System.Collections.ObjectModel;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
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

        var profile = ProtectionProfile.Default;
        ProfileSummaryText.Text = $" {profile.Scope} • {profile.Intensity} • {profile.BrowserMode} browser mode";

        _applicationView = CollectionViewSource.GetDefaultView(_applications);
        _applicationView.Filter = MatchesApplicationSearch;
        ApplicationsGrid.ItemsSource = _applicationView;

        RefreshApplicationCatalog();
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await SyncSelectionWithServiceAsync(showErrors: false);
    }

    private bool MatchesApplicationSearch(object item)
    {
        if (item is not ApplicationEntry application)
            return false;

        var query = ApplicationSearchTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(query))
            return true;

        return application.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               application.ExecutablePath.Contains(query, StringComparison.OrdinalIgnoreCase);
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

            _applicationView.Refresh();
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

    private async void SaveSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var selectedPaths = _applications
                .Where(item => item.IsSelected)
                .Select(item => item.ExecutablePath)
                .ToArray();

            ApplicationSelectionStore.Save(selectedPaths);
            UpdateCatalogStatus();

            var synced = await SyncSelectionWithServiceAsync(showErrors: true);
            if (synced)
            {
                MessageBox.Show(
                    $"Selection saved and {selectedPaths.Length} application(s) delivered to the Aegis service.",
                    "Aegis",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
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

    private async Task<bool> SyncSelectionWithServiceAsync(bool showErrors)
    {
        var selectedPaths = ApplicationSelectionStore.Load().ToArray();

        try
        {
            await using var pipe = new NamedPipeClientStream(
                ".",
                ServiceProtocol.PipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);

            await pipe.ConnectAsync(5000);

            using var writer = new StreamWriter(
                pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(
                pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
                bufferSize: 1024, leaveOpen: true);

            var payload = JsonSerializer.Serialize(selectedPaths);
            var command = $"{ServiceProtocol.SetApplicationsCommand} {payload}";
            if (command.Length > ServiceProtocol.MaximumMessageLength)
                throw new InvalidOperationException("The selected application list is too large.");

            await writer.WriteLineAsync(command);
            var response = await reader.ReadLineAsync();
            if (string.IsNullOrWhiteSpace(response))
                throw new IOException("The service returned an empty response.");

            using var document = JsonDocument.Parse(response);
            var root = document.RootElement;
            var ok = root.TryGetProperty("ok", out var okValue) &&
                     okValue.ValueKind == JsonValueKind.True;

            if (!ok)
            {
                var error = root.TryGetProperty("error", out var errorValue)
                    ? errorValue.GetString()
                    : "The service rejected the application list.";
                throw new InvalidOperationException(error);
            }

            var accepted = root.TryGetProperty("accepted", out var acceptedValue)
                ? acceptedValue.GetInt32()
                : selectedPaths.Length;
            var monitoringEnabled = root.TryGetProperty("monitoringEnabled", out var monitoringValue) &&
                                    monitoringValue.ValueKind == JsonValueKind.True;

            ServiceStatusText.Text = monitoringEnabled
                ? $"Service: Running • monitoring {accepted} selected app(s)"
                : $"Service: Running • {accepted} saved • monitoring unavailable";
            return true;
        }
        catch (Exception ex) when (
            ex is IOException or TimeoutException or JsonException or InvalidOperationException)
        {
            ServiceStatusText.Text = "Service: selection saved locally; sync unavailable";

            if (showErrors)
            {
                MessageBox.Show(
                    $"The selection was saved locally, but could not be delivered to the service.\n\n{ex.Message}",
                    "Aegis service unavailable",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            return false;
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

            await pipe.ConnectAsync(5000);

            using var writer = new StreamWriter(
                pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(
                pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
                bufferSize: 1024, leaveOpen: true);

            await writer.WriteLineAsync(ServiceProtocol.StatusCommand);
            var response = await reader.ReadLineAsync();

            if (string.IsNullOrWhiteSpace(response))
            {
                ServiceStatusText.Text = "Service status: no response";
                return;
            }

            using var document = JsonDocument.Parse(response);
            var root = document.RootElement;
            var ok = root.TryGetProperty("ok", out var okValue) &&
                     okValue.ValueKind == JsonValueKind.True;
            var state = root.TryGetProperty("state", out var stateValue)
                ? stateValue.GetString()
                : null;
            var count = root.TryGetProperty("protectedApplicationCount", out var countValue)
                ? countValue.GetInt32()
                : 0;
            var monitoringEnabled = root.TryGetProperty("monitoringEnabled", out var monitoringValue) &&
                                    monitoringValue.ValueKind == JsonValueKind.True;
            var activeCount = root.TryGetProperty("activeSelectedProcessCount", out var activeValue)
                ? activeValue.GetInt32()
                : 0;

            ServiceStatusText.Text = ok
                ? monitoringEnabled
                    ? $"Service: {state ?? "Running"} • {count} selected • {activeCount} running"
                    : $"Service: {state ?? "Running"} • monitoring unavailable"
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
