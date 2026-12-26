using System.Runtime.Versioning;
using System.ServiceProcess;
using Aegis.WatchdogService;

var options = WatchdogServiceOptions.Parse(args);

if (options.ConsoleMode)
{
    Console.WriteLine("Aegis.WatchdogService running in --console diagnostic mode.");
    Console.WriteLine($"  Agent exe:   {options.AgentExecutablePath}");
    Console.WriteLine($"  Heartbeat:   {options.HeartbeatPath}");
    Console.WriteLine($"  Poll/Timeout: {options.PollInterval.TotalSeconds:0}s / {options.HeartbeatTimeout.TotalSeconds:0}s");
    Console.WriteLine($"  Limits:      {options.MaxRestartsPerWindow} restarts / {options.RestartWindow.TotalMinutes:0}m (backoff {options.BaseBackoff.TotalSeconds:0}s..{options.MaxBackoff.TotalSeconds:0}s)");

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cts.Cancel();
    };

    var host = new WatchdogServiceHost(
        options,
        log: message => Console.WriteLine($"[{DateTimeOffset.UtcNow:O}] {message}"));

    await host.RunLoopAsync(cts.Token);
    return 0;
}

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("Windows Service Control Manager mode requires Windows. Use --console for diagnostic mode.");
    return 1;
}

using var service = new AegisWatchdogWindowsService(options);
ServiceBase.Run(service);
return 0;

[SupportedOSPlatform("windows")]
internal sealed class AegisWatchdogWindowsService : ServiceBase
{
    private readonly WatchdogServiceHost _host;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public AegisWatchdogWindowsService(WatchdogServiceOptions options)
    {
        ServiceName = WatchdogServiceOptions.DefaultServiceName;
        CanStop = true;
        CanShutdown = true;
        AutoLog = true;

        _host = new WatchdogServiceHost(options);
    }

    protected override void OnStart(string[] args)
    {
        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => _host.RunLoopAsync(_cts.Token));
    }

    protected override void OnStop() => StopLoopBounded();

    protected override void OnShutdown() => StopLoopBounded();

    private void StopLoopBounded()
    {
        var cts = _cts;
        var task = _loopTask;
        if (cts is null)
            return;

        try
        {
            cts.Cancel();
            task?.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // Expected when loop exits via cancellation.
        }
        finally
        {
            cts.Dispose();
            _cts = null;
            _loopTask = null;
        }
    }
}
