namespace Aegis.DesktopGui;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        // Separate app data directory so Aegis-Windows Lite never collides with the main Falconsai config/audit files.
        var baseDir = Path.Combine(
            string.IsNullOrWhiteSpace(localAppData) ? AppContext.BaseDirectory : localAppData,
            "AegisWindowsLite");
        Directory.CreateDirectory(baseDir);

        var configPath = Path.Combine(baseDir, "config.json");
        var auditPath = Path.Combine(baseDir, "audit.jsonl");

        try
        {
            Application.Run(new MainForm(configPath, auditPath));
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Aegis-Windows Lite encountered an unexpected startup error:\n\n{ex.Message}",
                "Aegis-Windows Lite Error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }
}
