using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Windows;
using Aegis.Core;

namespace Aegis.UI;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        var profile = ProtectionProfile.Default;
        ScopeValue.Text = profile.Scope.ToString();
        IntensityValue.Text = profile.Intensity.ToString();
        BrowserModeValue.Text = profile.BrowserMode.ToString();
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
