using Aegis.Desktop;

try
{
    var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    var baseDir = Path.Combine(
        string.IsNullOrWhiteSpace(localAppData) ? AppContext.BaseDirectory : localAppData,
        "AegisWindows");
    Directory.CreateDirectory(baseDir);

    var configPath = Path.Combine(baseDir, "config.json");
    var auditPath = Path.Combine(baseDir, "audit.jsonl");

    var runner = new CliRunner(configPath, auditPath);

    // When double-clicked with no arguments, launch an interactive console menu instead of exiting immediately.
    if (args.Length == 0)
    {
        Console.WriteLine("============================================================");
        Console.WriteLine("  Aegis-Windows Stage A v1 (Interactive Console Host)");
        Console.WriteLine("  Tip: For the graphical interface, launch Aegis.DesktopGui.exe");
        Console.WriteLine("============================================================");
        await runner.RunAsync(["--status"]);

        while (true)
        {
            Console.WriteLine();
            Console.WriteLine("[1] Status   [2] List Processes   [3] List Targets   [4] List Windows");
            Console.WriteLine("[5] Run Single Fail-Closed Check  [6] View Audit     [7] Help     [0] Exit");
            Console.Write("Select option: ");
            var choice = Console.ReadLine()?.Trim();

            switch (choice)
            {
                case "1":
                    await runner.RunAsync(["--status"]);
                    break;
                case "2":
                    await runner.RunAsync(["--list-processes"]);
                    break;
                case "3":
                    await runner.RunAsync(["--list-targets"]);
                    break;
                case "4":
                    await runner.RunAsync(["--list-windows"]);
                    break;
                case "5":
                    await runner.RunAsync(["--run"]);
                    break;
                case "6":
                    await runner.RunAsync(["--audit"]);
                    break;
                case "7":
                    await runner.RunAsync(["--help"]);
                    break;
                case "0":
                case null:
                case "":
                    return 0;
                default:
                    Console.WriteLine("Invalid option. Enter 0-7.");
                    break;
            }
        }
    }

    return await runner.RunAsync(args);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Aegis.Desktop fatal startup error: {ex.Message}");
    if (args.Length == 0)
    {
        Console.WriteLine("Press Enter to exit...");
        Console.ReadLine();
    }
    return 1;
}
