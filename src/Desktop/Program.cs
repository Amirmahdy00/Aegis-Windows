using Aegis.Desktop;

var baseDir = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "AegisWindows");
var configPath = Path.Combine(baseDir, "config.json");
var auditPath = Path.Combine(baseDir, "audit.jsonl");

var runner = new CliRunner(configPath, auditPath);
return await runner.RunAsync(args);
