using Aegis.ProcessControl;
using Aegis.SharedContracts;

namespace Aegis.SessionAgent;

public sealed record MonitoringSnapshot(
    bool IsRunning,
    DateTimeOffset LastTickUtc,
    EnforcementDecision? LastDecision,
    HealthState Health,
    long TickCount,
    OrchestratorTelemetry? Telemetry = null);

/// <summary>
/// Cancellable background PeriodicTimer monitoring host wrapping SessionAgentOrchestrator.
/// Selects processes matching registered target policies instead of blindly checking only candidates[0].
/// Pauses capture promptly outside active schedule windows and stops cleanly on pause/exit.
/// </summary>
public sealed class MonitoringHost : IAsyncDisposable
{
    private readonly SessionAgentOrchestrator _orchestrator;
    private readonly IProcessEnumerator _enumerator;
    private readonly TimeSpan _cadence;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private long _tickCount;

    public event Action<MonitoringSnapshot>? SnapshotUpdated;

    public MonitoringHost(
        SessionAgentOrchestrator orchestrator,
        IProcessEnumerator enumerator,
        TimeSpan cadence,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(orchestrator);
        ArgumentNullException.ThrowIfNull(enumerator);
        if (cadence <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(cadence), "Cadence must be positive.");

        _orchestrator = orchestrator;
        _enumerator = enumerator;
        _cadence = cadence;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
                return _loopTask is { IsCompleted: false };
        }
    }

    public long TickCount => Interlocked.Read(ref _tickCount);

    public void Start()
    {
        lock (_gate)
        {
            if (_loopTask is { IsCompleted: false })
                return;

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _loopTask = Task.Run(() => RunLoopAsync(token), token);
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? task;

        lock (_gate)
        {
            cts = _cts;
            task = _loopTask;
            _cts = null;
            _loopTask = null;
        }

        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
        }

        if (task is not null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on clean shutdown.
            }
        }

        _orchestrator.StopCapture();
        SnapshotUpdated?.Invoke(new MonitoringSnapshot(
            IsRunning: false,
            LastTickUtc: _clock(),
            LastDecision: null,
            Health: _orchestrator.CurrentHealth,
            TickCount: TickCount,
            Telemetry: _orchestrator.LastTelemetry));
    }

    public async Task<MonitoringSnapshot> RunTickOnceAsync(CancellationToken cancellationToken = default)
    {
        var nowUtc = _clock();
        var candidates = _enumerator.EnumerateAccessibleProcesses();
        EnforcementDecision? decision = null;

        if (candidates.Count > 0)
        {
            var matched = _orchestrator.FindMatchingCandidates(candidates);
            if (matched.Count > 0)
            {
                foreach (var target in matched)
                {
                    var d = await _orchestrator.TickAsync(target, nowUtc, _cadence, cancellationToken)
                        .ConfigureAwait(false);
                    decision = d;
                    if (d.Action != EnforcementAction.None)
                        break;
                }
            }
            else
            {
                // No running process matched an enabled target policy; still tick once so schedule-inactive
                // or target-not-matched status is surfaced accurately.
                decision = await _orchestrator.TickAsync(candidates[0], nowUtc, _cadence, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        var count = Interlocked.Increment(ref _tickCount);
        var snapshot = new MonitoringSnapshot(
            IsRunning: IsRunning,
            LastTickUtc: nowUtc,
            LastDecision: decision,
            Health: _orchestrator.CurrentHealth,
            TickCount: count,
            Telemetry: _orchestrator.LastTelemetry);

        SnapshotUpdated?.Invoke(snapshot);
        return snapshot;
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_cadence);

        // Execute an immediate first tick so status reflects reality promptly.
        if (!cancellationToken.IsCancellationRequested)
        {
            await RunTickOnceAsync(cancellationToken).ConfigureAwait(false);
        }

        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            await RunTickOnceAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }
}
