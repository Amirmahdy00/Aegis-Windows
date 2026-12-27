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
/// surfaces highest-priority telemetry across all targets inspected in a tick,
/// adjusts polling cadence based on tick-wide score/confirmation/grace state, optionally writes
/// metadata-only heartbeats for watchdog/uninstall-guard checks, and stops cleanly on pause/exit.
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
    private readonly HeartbeatFileStore? _heartbeatStore;
    private readonly Func<bool>? _isScheduleActive;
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
        TimeSpan? elevatedCadence = null,
        HeartbeatFileStore? heartbeatStore = null,
        Func<bool>? isScheduleActive = null)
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
        _heartbeatStore = heartbeatStore;
        _isScheduleActive = isScheduleActive;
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

    public static bool IsTelemetryElevated(OrchestratorTelemetry? telemetry) =>
        telemetry is not null &&
        ((telemetry.LastScore is double score && score >= ElevatedScoreThreshold) ||
         telemetry.ConsecutivePositives >= 1 ||
         telemetry.GracePeriodActive);

    public static int GetTelemetryPriorityRank(
        OrchestratorTelemetry? telemetry,
        EnforcementDecision? decision,
        HealthState? health)
    {
        if (decision is not null && decision.Action != EnforcementAction.None)
            return 4;

        if (IsTelemetryElevated(telemetry))
            return 3;

        if (telemetry is not null &&
            telemetry.LastScore is double &&
            !telemetry.CaptureStatus.StartsWith("not_inspectable_", StringComparison.OrdinalIgnoreCase) &&
            health?.Overall != ComponentHealth.DegradedFailClosed)
        {
            return 2;
        }

        return 1;
    }

    public static bool ShouldReplaceBestTelemetry(
        OrchestratorTelemetry? currentBestTelemetry,
        EnforcementDecision? currentBestDecision,
        HealthState? currentBestHealth,
        OrchestratorTelemetry? candidateTelemetry,
        EnforcementDecision? candidateDecision,
        HealthState? candidateHealth)
    {
        if (currentBestDecision is null)
            return true;

        var candidateRank = GetTelemetryPriorityRank(candidateTelemetry, candidateDecision, candidateHealth);
        var bestRank = GetTelemetryPriorityRank(currentBestTelemetry, currentBestDecision, currentBestHealth);
        if (candidateRank != bestRank)
            return candidateRank > bestRank;

        var candidateCount = candidateTelemetry?.ConsecutivePositives ?? 0;
        var bestCount = currentBestTelemetry?.ConsecutivePositives ?? 0;
        if (candidateCount != bestCount)
            return candidateCount > bestCount;

        var candidateGrace = candidateTelemetry?.GracePeriodActive ?? false;
        var bestGrace = currentBestTelemetry?.GracePeriodActive ?? false;
        if (candidateGrace != bestGrace)
            return candidateGrace;

        var candidateScore = candidateTelemetry?.LastScore ?? double.NegativeInfinity;
        var bestScore = currentBestTelemetry?.LastScore ?? double.NegativeInfinity;
        return candidateScore > bestScore;
    }

    public static TimeSpan ComputeNextCadence(
        OrchestratorTelemetry? telemetry,
        TimeSpan idleCadence,
        TimeSpan? elevatedCadence)
    {
        if (elevatedCadence is null || telemetry is null)
            return idleCadence;

        return IsTelemetryElevated(telemetry) ? elevatedCadence.Value : idleCadence;
    }

    public static TimeSpan ComputeNextCadence(
        IEnumerable<OrchestratorTelemetry?> telemetries,
        TimeSpan idleCadence,
        TimeSpan? elevatedCadence)
    {
        if (elevatedCadence is null || telemetries is null)
            return idleCadence;

        foreach (var telemetry in telemetries)
        {
            if (IsTelemetryElevated(telemetry))
                return elevatedCadence.Value;
        }

        return idleCadence;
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
        var stopUtc = _clock();
        TryWriteHeartbeat(stopUtc, scheduleActiveOverride: false);
        SnapshotUpdated?.Invoke(new MonitoringSnapshot(
            IsRunning: false,
            LastTickUtc: stopUtc,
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
        EnforcementDecision? bestDecision = null;
        OrchestratorTelemetry? bestTelemetry = null;
        HealthState? bestHealth = null;
        var tickTelemetries = new List<OrchestratorTelemetry?>();

        if (candidates.Count > 0)
        {
            var selected = _orchestrator.SelectCandidatesForTick(candidates);
            if (selected.Count > 0)
            {
                foreach (var target in selected)
                {
                    var d = await _orchestrator.TickAsync(target, nowUtc, _idleCadence, cancellationToken)
                        .ConfigureAwait(false);
                    var t = _orchestrator.LastTelemetry;
                    var h = _orchestrator.CurrentHealth;
                    tickTelemetries.Add(t);

                    if (ShouldReplaceBestTelemetry(bestTelemetry, bestDecision, bestHealth, t, d, h))
                    {
                        bestDecision = d;
                        bestTelemetry = t;
                        bestHealth = h;
                    }

                    if (d.Action != EnforcementAction.None)
                        break;
                }
            }
            else
            {
                // No running process matched an enabled target policy; still tick once so schedule-inactive
                // or target-not-matched status is surfaced accurately.
                bestDecision = await _orchestrator.TickAsync(candidates[0], nowUtc, _idleCadence, cancellationToken)
                    .ConfigureAwait(false);
                bestTelemetry = _orchestrator.LastTelemetry;
                bestHealth = _orchestrator.CurrentHealth;
                tickTelemetries.Add(bestTelemetry);
            }
        }

        var nextCadence = ComputeNextCadence(tickTelemetries, _idleCadence, _elevatedCadence);
        var effectiveTelemetry = bestTelemetry ?? _orchestrator.LastTelemetry;
        var effectiveHealth = bestHealth ?? _orchestrator.CurrentHealth;
        var count = Interlocked.Increment(ref _tickCount);
        var snapshot = new MonitoringSnapshot(
            IsRunning: IsRunning,
            LastTickUtc: nowUtc,
            LastDecision: bestDecision,
            Health: effectiveHealth,
            TickCount: count,
            Telemetry: effectiveTelemetry,
            NextCadence: nextCadence);

        TryWriteHeartbeat(nowUtc);
        SnapshotUpdated?.Invoke(snapshot);
        return snapshot;
    }

    private void TryWriteHeartbeat(DateTimeOffset nowUtc, bool? scheduleActiveOverride = null)
    {
        if (_heartbeatStore is null)
            return;

        try
        {
            var scheduleActive = scheduleActiveOverride ?? (_isScheduleActive?.Invoke() ?? false);
            _heartbeatStore.Write(new AgentHeartbeat(
                ProcessId: Environment.ProcessId,
                LastHeartbeatUtc: nowUtc,
                ScheduleActive: scheduleActive,
                ActiveWindowId: null,
                Version: "lite"));
        }
        catch
        {
            // Best-effort metadata heartbeat; never crash the monitoring loop on transient I/O errors.
        }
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
