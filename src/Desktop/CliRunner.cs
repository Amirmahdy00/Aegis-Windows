using Aegis.Capture;
using Aegis.Inference;
using Aegis.Policy;
using Aegis.ProcessControl;
using Aegis.SessionAgent;
using Aegis.SharedContracts;
using Aegis.Storage;

namespace Aegis.Desktop;

/// <summary>
/// Testable Stage A v1 CLI host wiring config, target registry, scheduling, metadata-only audit,
/// read-only process enumeration, fail-closed capture stub, and fail-closed classifier.
/// </summary>
public sealed class CliRunner
{
    private readonly string _configPath;
    private readonly string _auditPath;
    private readonly IProcessEnumerator _enumerator;
    private readonly TextWriter _output;

    public CliRunner(
        string configPath,
        string auditPath,
        IProcessEnumerator? enumerator = null,
        TextWriter? output = null)
    {
        _configPath = configPath;
        _auditPath = auditPath;
        _enumerator = enumerator ?? new RunningProcessEnumerator();
        _output = output ?? Console.Out;
    }

    public async Task<int> RunAsync(string[] args, DateTimeOffset? nowUtcOverride = null)
    {
        var nowUtc = nowUtcOverride ?? DateTimeOffset.UtcNow;
        if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
        {
            PrintHelp();
            return 0;
        }

        var command = args[0].ToLowerInvariant();
        var configStore = new JsonConfigStore(_configPath);

        switch (command)
        {
            case "--status":
                return HandleStatus(configStore, nowUtc);
            case "--list-processes":
                return HandleListProcesses();
            case "--list-targets":
                return HandleListTargets(configStore);
            case "--add-target":
                return HandleAddTarget(configStore, args);
            case "--list-windows":
                return HandleListWindows(configStore);
            case "--add-window":
                return HandleAddWindow(configStore, args);
            case "--audit":
                return HandleAudit(configStore, args, nowUtc);
            case "--run":
                return await HandleRunOnceAsync(configStore, nowUtc);
            default:
                _output.WriteLine($"Unknown command: {args[0]}");
                PrintHelp();
                return 2;
        }
    }

    private void PrintHelp()
    {
        _output.WriteLine("Aegis-Windows Stage A v1 CLI (fail-closed host)");
        _output.WriteLine("Commands:");
        _output.WriteLine("  --status");
        _output.WriteLine("  --list-processes");
        _output.WriteLine("  --add-target --id <id> --label <label> --path <exePath> [--signer <thumbprint>] [--allow-terminate]");
        _output.WriteLine("  --list-targets");
        _output.WriteLine("  --add-window --id <id> --start <HH:mm> --end <HH:mm> --days <Mon,Tue,...> [--tz <tzId>]");
        _output.WriteLine("  --list-windows");
        _output.WriteLine("  --audit [--prune]");
        _output.WriteLine("  --run");
        _output.WriteLine("  --help");
    }

    private int HandleStatus(JsonConfigStore configStore, DateTimeOffset nowUtc)
    {
        var load = configStore.Load();
        var capture = new WindowsGraphicsCaptureAdapterStub();
        var classifier = new FailClosedUnverifiedClassifier();

        _output.WriteLine("Aegis-Windows Stage A v1 Status");
        _output.WriteLine($"Config path: {_configPath}");
        _output.WriteLine($"Config valid: {load.IsValid} ({load.ReasonCode})");
        _output.WriteLine($"Whole-desktop capture fallback: {capture.AllowWholeDesktopFallback}");
        _output.WriteLine($"Approved local ONNX model ready: {classifier.IsModelReady}");

        if (!load.IsValid || load.Config is null)
        {
            _output.WriteLine($"Error: {load.Detail}");
            _output.WriteLine("Enforcement state: FailClosed (invalid config)");
            return 1;
        }

        var engine = new ScheduleEngine();
        engine.SetWindows(load.Config.ScheduleWindows.Select(w => w.ToDomainWindow()));
        var eval = engine.Evaluate(nowUtc);

        _output.WriteLine($"Targets configured: {load.Config.Targets.Count}");
        _output.WriteLine($"Schedule windows configured: {load.Config.ScheduleWindows.Count}");
        _output.WriteLine($"Schedule active now (UTC {nowUtc:O}): {eval.IsActive} ({eval.ReasonCode})");
        _output.WriteLine("Enforcement state: DegradedFailClosed (no verified local ONNX model; live WGC not validated)");
        return 0;
    }

    private int HandleListProcesses()
    {
        var processes = _enumerator.EnumerateAccessibleProcesses();
        if (processes.Count == 0)
        {
            _output.WriteLine("No accessible running processes enumerated.");
            return 0;
        }

        foreach (var proc in processes)
        {
            _output.WriteLine($"PID={proc.ProcessId} CreatedUtc={proc.CreationTimeUtc:O} Path={proc.NormalizedPath}");
        }
        return 0;
    }

    private int HandleListTargets(JsonConfigStore configStore)
    {
        var load = configStore.Load();
        if (!load.IsValid || load.Config is null)
        {
            _output.WriteLine($"Config error ({load.ReasonCode}): {load.Detail}");
            return 1;
        }

        if (load.Config.Targets.Count == 0)
        {
            _output.WriteLine("No targets configured.");
            return 0;
        }

        foreach (var t in load.Config.Targets)
        {
            _output.WriteLine($"ID={t.PolicyId} Label={t.DisplayLabel} Path={t.NormalizedExecutablePath} Signer={t.RequiredSignerThumbprint ?? "(none)"} Enabled={t.Enabled} AllowSingleTerminate={t.AllowSingleProcessTermination}");
        }
        return 0;
    }

    private int HandleAddTarget(JsonConfigStore configStore, string[] args)
    {
        var id = GetOption(args, "--id");
        var label = GetOption(args, "--label");
        var path = GetOption(args, "--path");
        var signer = GetOption(args, "--signer");
        var allowTerminate = args.Contains("--allow-terminate", StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(path))
        {
            _output.WriteLine("Usage: --add-target --id <id> --label <label> --path <exePath> [--signer <thumbprint>] [--allow-terminate]");
            return 2;
        }

        var load = configStore.Load();
        if (!load.IsValid || load.Config is null)
        {
            _output.WriteLine($"Config error ({load.ReasonCode}): {load.Detail}");
            return 1;
        }

        var normalizedPath = TargetRegistry.NormalizePath(path);
        var updatedTargets = load.Config.Targets
            .Where(t => !string.Equals(t.PolicyId, id, StringComparison.OrdinalIgnoreCase))
            .ToList();

        updatedTargets.Add(new TargetPolicy(id, label, normalizedPath, signer, Enabled: true, AllowSingleProcessTermination: allowTerminate));
        configStore.Save(load.Config with { Targets = updatedTargets });

        _output.WriteLine($"Saved target '{id}' -> {normalizedPath}");
        return 0;
    }

    private int HandleListWindows(JsonConfigStore configStore)
    {
        var load = configStore.Load();
        if (!load.IsValid || load.Config is null)
        {
            _output.WriteLine($"Config error ({load.ReasonCode}): {load.Detail}");
            return 1;
        }

        if (load.Config.ScheduleWindows.Count == 0)
        {
            _output.WriteLine("No schedule windows configured.");
            return 0;
        }

        foreach (var w in load.Config.ScheduleWindows)
        {
            _output.WriteLine($"ID={w.WindowId} [{w.StartLocal}, {w.EndLocal}) Days={string.Join(",", w.DaysOfWeek)} TZ={w.TimeZoneId} Enabled={w.Enabled}");
        }
        return 0;
    }

    private int HandleAddWindow(JsonConfigStore configStore, string[] args)
    {
        var id = GetOption(args, "--id");
        var start = GetOption(args, "--start");
        var end = GetOption(args, "--end");
        var daysRaw = GetOption(args, "--days");
        var tz = GetOption(args, "--tz") ?? "UTC";

        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(start) ||
            string.IsNullOrWhiteSpace(end) || string.IsNullOrWhiteSpace(daysRaw))
        {
            _output.WriteLine("Usage: --add-window --id <id> --start <HH:mm> --end <HH:mm> --days <Mon,Tue,...> [--tz <tzId>]");
            return 2;
        }

        if (!TryParseDays(daysRaw, out var days))
        {
            _output.WriteLine($"Invalid --days value '{daysRaw}'. Use names like Mon,Tue,Wed or Monday,Tuesday.");
            return 2;
        }

        var load = configStore.Load();
        if (!load.IsValid || load.Config is null)
        {
            _output.WriteLine($"Config error ({load.ReasonCode}): {load.Detail}");
            return 1;
        }

        var newWindow = new ScheduleWindowConfig(id, start, end, days, tz, Enabled: true);
        try
        {
            _ = newWindow.ToDomainWindow();
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            _output.WriteLine($"Invalid window: {ex.Message}");
            return 2;
        }

        var updatedWindows = load.Config.ScheduleWindows
            .Where(w => !string.Equals(w.WindowId, id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        updatedWindows.Add(newWindow);

        configStore.Save(load.Config with { ScheduleWindows = updatedWindows });
        _output.WriteLine($"Saved schedule window '{id}' [{start}, {end}) TZ={tz}");
        return 0;
    }

    private int HandleAudit(JsonConfigStore configStore, string[] args, DateTimeOffset nowUtc)
    {
        var load = configStore.Load();
        var retentionDays = load.Config?.AuditRetentionDaysPlaceholder ?? 14;
        var maxEntries = load.Config?.AuditMaxEntriesPlaceholder ?? 10000;
        var store = new JsonLinesAuditStore(_auditPath, new AuditStoreOptions(TimeSpan.FromDays(retentionDays), maxEntries));

        if (args.Contains("--prune", StringComparer.OrdinalIgnoreCase))
        {
            var removed = store.Prune(nowUtc);
            _output.WriteLine($"Pruned {removed} expired/excess audit entries.");
        }

        var events = store.ReadAll();
        if (events.Count == 0)
        {
            _output.WriteLine("No metadata audit events recorded.");
            return 0;
        }

        foreach (var e in events)
        {
            _output.WriteLine($"{e.TimestampUtc:O} {e.EventType} Reason={e.ReasonCode} Policy={e.PolicyId ?? "-"} PID={(e.ProcessId?.ToString() ?? "-")}");
        }
        return 0;
    }

    private async Task<int> HandleRunOnceAsync(JsonConfigStore configStore, DateTimeOffset nowUtc)
    {
        var load = configStore.Load();
        if (!load.IsValid || load.Config is null)
        {
            _output.WriteLine($"Fail-closed: config invalid ({load.ReasonCode}): {load.Detail}");
            return 1;
        }

        var cfg = load.Config;
        var schedule = new ScheduleEngine();
        schedule.SetWindows(cfg.ScheduleWindows.Select(w => w.ToDomainWindow()));

        var registry = new TargetRegistry();
        foreach (var t in cfg.Targets)
            registry.Register(t);

        var capture = new WindowsGraphicsCaptureAdapterStub();
        var queue = new BoundedDropOldestQueue<CapturedFrame>(cfg.QueueCapacityPlaceholder);
        var classifier = new FailClosedUnverifiedClassifier();
        var decisionEngine = new DecisionEngine(new DecisionConfig(
            cfg.PositiveThresholdPlaceholder,
            cfg.ConfirmationCountPlaceholder,
            TimeSpan.FromMilliseconds(cfg.MaxFrameAgeMsPlaceholder),
            TimeSpan.FromMilliseconds(cfg.GracePeriodMsPlaceholder)));
        var controller = new ProcessController(new NoOpProcessInspector());
        var audit = new JsonLinesAuditStore(_auditPath, new AuditStoreOptions(TimeSpan.FromDays(cfg.AuditRetentionDaysPlaceholder), cfg.AuditMaxEntriesPlaceholder));

        var orchestrator = new SessionAgentOrchestrator(schedule, registry, capture, queue, classifier, decisionEngine, controller, audit);
        var candidates = _enumerator.EnumerateAccessibleProcesses();

        _output.WriteLine($"Running single fail-closed orchestration tick across {candidates.Count} accessible processes...");
        if (candidates.Count == 0)
        {
            _output.WriteLine("No accessible processes found.");
            return 0;
        }

        var anyEvaluated = 0;
        foreach (var proc in candidates)
        {
            var decision = await orchestrator.TickAsync(proc, nowUtc);
            anyEvaluated++;
            if (decision.ReasonCode is "model_unavailable_fail_closed" or "schedule_inactive")
            {
                _output.WriteLine($"Tick result: Action={decision.Action} Reason={decision.ReasonCode} FailClosed={decision.FailClosed} Health={orchestrator.CurrentHealth.Overall}");
                return 0;
            }
        }

        _output.WriteLine($"Evaluated {anyEvaluated} process(es). Final health: {orchestrator.CurrentHealth.Overall} ({orchestrator.CurrentHealth.StatusCode})");
        return 0;
    }

    private static string? GetOption(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private static bool TryParseDays(string raw, out List<DayOfWeek> days)
    {
        days = new List<DayOfWeek>();
        foreach (var token in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var normalized = token.ToLowerInvariant() switch
            {
                "mon" or "monday" => DayOfWeek.Monday,
                "tue" or "tuesday" => DayOfWeek.Tuesday,
                "wed" or "wednesday" => DayOfWeek.Wednesday,
                "thu" or "thursday" => DayOfWeek.Thursday,
                "fri" or "friday" => DayOfWeek.Friday,
                "sat" or "saturday" => DayOfWeek.Saturday,
                "sun" or "sunday" => DayOfWeek.Sunday,
                _ => (DayOfWeek?)null
            };

            if (normalized is null)
                return false;
            if (!days.Contains(normalized.Value))
                days.Add(normalized.Value);
        }

        return days.Count > 0;
    }

    private sealed class NoOpProcessInspector : IProcessInspector
    {
        public ProcessInstanceId? InspectLiveInstance(int processId) => null;
        public bool RequestGracefulClose(int processId) => false;
        public bool TerminateSingleProcess(int processId) => false;
    }
}
