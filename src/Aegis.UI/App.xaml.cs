using System.Text.Json;
using Aegis.Core;

namespace Aegis.UI;

public partial class App : System.Windows.Application
{
    protected override async void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(argument =>
                string.Equals(argument, "--ipc-self-test", StringComparison.OrdinalIgnoreCase)))
        {
            var exitCode = 1;
            try
            {
                var response = await ServicePipeClient.SendCommandAsync(
                    $"{ServiceProtocol.SetApplicationsCommand} []");
                using var document = JsonDocument.Parse(response);
                if (document.RootElement.TryGetProperty("ok", out var okValue) &&
                    okValue.ValueKind == JsonValueKind.True)
                {
                    exitCode = 0;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"Aegis UI IPC self-test failed: {ex}");
            }

            Shutdown(exitCode);
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }
}
