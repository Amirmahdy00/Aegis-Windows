namespace Aegis.DesktopGui;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var baseDir = Path.Combine(
            string.IsNullOrWhiteSpace(localAppData) ? AppContext.BaseDirectory : localAppData,
            "AegisWindows");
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
                $"Aegis-Windows encountered an unexpected startup error:\n\n{ex.Message}",
                "Aegis-Windows Error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }
}
