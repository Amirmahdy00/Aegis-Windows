using Aegis.ProcessControl;
using Aegis.SharedContracts;

namespace Aegis.SessionAgent;

public sealed record MonitoringSnapshot(
    bool IsRunning,
    DateTimeOffset LastTickUtc,
    EnforcementDecision? LastDecision,
    HealthState Health,
    long TickCount,
    OrchestratorTelemetry? Telemetry = null,
    TimeSpan? NextCadence = null);

/// <summary>
/// Cancellable background adaptive monitoring host wrapping SessionAgentOrchestrator.
/// Selects windowed target processes first (skipping windowless helper PIDs when a windowed PID exists),
/// adjusts polling cadence based on score/confirmation/grace state, and stops cleanly on pause/exit.
/// </summary>
public sealed class MonitoringHost : IAsyncDisposable
{
    public const double ElevatedScoreThreshold = 0.60;
    public static readonly TimeSpan DefaultIdleCadence = TimeSpan.FromMilliseconds(4000);
    public static readonly TimeSpan DefaultElevatedCadence = TimeSpan.FromMilliseconds(1000);

    private readonly SessionAgentOrchestrator _orchestrator;
    private readonly IProcessEnumerator _enumerator;
    private readonly TimeSpan _idleCadence;
    private readonly TimeSpan? _elevatedCadence;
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
        Func<DateTimeOffset>? clock = null,
        TimeSpan? elevatedCadence = null)
    {
        ArgumentNullException.ThrowIfNull(orchestrator);
        ArgumentNullException.ThrowIfNull(enumerator);
        if (cadence <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(cadence), "Cadence must be positive.");
        if (elevatedCadence is not null && elevatedCadence.Value <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(elevatedCadence), "Elevated cadence must be positive.");

        _orchestrator = orchestrator;
        _enumerator = enumerator;
        _idleCadence = cadence;
        _elevatedCadence = elevatedCadence;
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

    public static TimeSpan ComputeNextCadence(
        OrchestratorTelemetry? telemetry,
        TimeSpan idleCadence,
        TimeSpan? elevatedCadence)
    {
        if (elevatedCadence is null || telemetry is null)
            return idleCadence;

        var isElevated =
            (telemetry.LastScore is double score && score >= ElevatedScoreThreshold) ||
            telemetry.ConsecutivePositives >= 1 ||
            telemetry.GracePeriodActive;

        return isElevated ? elevatedCadence.Value : idleCadence;
    }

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
            Telemetry: _orchestrator.LastTelemetry,
            NextCadence: null));
    }

    public async Task<MonitoringSnapshot> RunTickOnceAsync(CancellationToken cancellationToken = default)
    {
        var nowUtc = _clock();
        var candidates = _enumerator.EnumerateAccessibleProcesses();
        EnforcementDecision? decision = null;

        if (candidates.Count > 0)
        {
            var selected = _orchestrator.SelectCandidatesForTick(candidates);
            if (selected.Count > 0)
            {
                foreach (var target in selected)
                {
                    var d = await _orchestrator.TickAsync(target, nowUtc, _idleCadence, cancellationToken)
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
                decision = await _orchestrator.TickAsync(candidates[0], nowUtc, _idleCadence, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        var nextCadence = ComputeNextCadence(_orchestrator.LastTelemetry, _idleCadence, _elevatedCadence);
        var count = Interlocked.Increment(ref _tickCount);
        var snapshot = new MonitoringSnapshot(
            IsRunning: IsRunning,
            LastTickUtc: nowUtc,
            LastDecision: decision,
            Health: _orchestrator.CurrentHealth,
            TickCount: count,
            Telemetry: _orchestrator.LastTelemetry,
            NextCadence: nextCadence);

        SnapshotUpdated?.Invoke(snapshot);
        return snapshot;
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var snapshot = await RunTickOnceAsync(cancellationToken).ConfigureAwait(false);
            var delay = snapshot.NextCadence ?? _idleCadence;
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }
}
