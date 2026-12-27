using System.Text;
using System.Text.Json;

namespace Aegis.SessionAgent;

/// <summary>
/// Metadata-only heartbeat written by the monitoring agent.
/// Used by AgentWatchdog and packaging/Uninstall-Guard.ps1 to detect active enforcement windows.
/// Contains NO frames, window titles, URLs, thumbnails, or embeddings.
/// </summary>
public sealed record AgentHeartbeat(
    int ProcessId,
    DateTimeOffset LastHeartbeatUtc,
    bool ScheduleActive,
    string? ActiveWindowId = null,
    string Version = "lite");

public sealed record WatchdogConfig(
    TimeSpan HeartbeatTimeout,
    int MaxRestartsPerWindow = 5,
    TimeSpan? RestartWindow = null,
    TimeSpan? BaseBackoff = null,
    TimeSpan? MaxBackoff = null)
{
    public static readonly TimeSpan DefaultHeartbeatTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan DefaultRestartWindow = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan DefaultBaseBackoff = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DefaultMaxBackoff = TimeSpan.FromSeconds(60);

    public TimeSpan EffectiveRestartWindow =>
        RestartWindow is { } rw && rw > TimeSpan.Zero ? rw : DefaultRestartWindow;

    public TimeSpan EffectiveBaseBackoff =>
        BaseBackoff is { } bb && bb > TimeSpan.Zero ? bb : DefaultBaseBackoff;

    public TimeSpan EffectiveMaxBackoff =>
        MaxBackoff is { } mb && mb > TimeSpan.Zero ? mb : DefaultMaxBackoff;
}

public sealed record WatchdogCheckResult(
    bool RestartAttempted,
    bool RestartSucceeded,
    string ReasonCode,
    TimeSpan? NextBackoff = null,
    int RestartsInWindow = 0);

public interface IAgentHealthProbe
{
    AgentHeartbeat? ReadLatestHeartbeat();
    bool IsProcessAlive(int processId);
}

public interface IAgentLauncher
{
    bool TryStartAgent();
}

/// <summary>
/// Lightweight, transparent heartbeat watchdog for Aegis-Windows Lite.
/// Detects when the monitoring agent stops unexpectedly during an active enforcement window
/// and restarts it with bounded restart limits and exponential backoff to prevent crash loops.
/// No stealth, no process hiding, no kernel drivers.
/// </summary>
public sealed class AgentWatchdog
{
    private readonly WatchdogConfig _config;
    private readonly IAgentHealthProbe _probe;
    private readonly IAgentLauncher _launcher;
    private readonly Queue<DateTimeOffset> _restartHistory = new();
    private DateTimeOffset? _nextAllowedRestartUtc;

    public AgentWatchdog(
        WatchdogConfig config,
        IAgentHealthProbe probe,
        IAgentLauncher launcher)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(launcher);

        _config = config;
        _probe = probe;
        _launcher = launcher;
    }

    public WatchdogCheckResult EvaluateAndRecover(DateTimeOffset nowUtc)
    {
        PruneRestartHistory(nowUtc);

        var heartbeat = _probe.ReadLatestHeartbeat();
        if (heartbeat is null)
        {
            return new WatchdogCheckResult(
                RestartAttempted: false,
                RestartSucceeded: false,
                ReasonCode: "no_heartbeat_available",
                RestartsInWindow: _restartHistory.Count);
        }

        if (!heartbeat.ScheduleActive)
        {
            _nextAllowedRestartUtc = null;
            return new WatchdogCheckResult(
                RestartAttempted: false,
                RestartSucceeded: false,
                ReasonCode: "schedule_inactive_no_restart",
                RestartsInWindow: _restartHistory.Count);
        }

        var isProcessAlive = _probe.IsProcessAlive(heartbeat.ProcessId);
        var isHeartbeatFresh = nowUtc - heartbeat.LastHeartbeatUtc <= _config.HeartbeatTimeout;

        if (isProcessAlive && isHeartbeatFresh)
        {
            _nextAllowedRestartUtc = null;
            return new WatchdogCheckResult(
                RestartAttempted: false,
                RestartSucceeded: false,
                ReasonCode: "agent_healthy",
                RestartsInWindow: _restartHistory.Count);
        }

        if (_restartHistory.Count >= _config.MaxRestartsPerWindow)
        {
            return new WatchdogCheckResult(
                RestartAttempted: false,
                RestartSucceeded: false,
                ReasonCode: "watchdog_max_restarts_exhausted_fail_closed",
                RestartsInWindow: _restartHistory.Count);
        }

        if (_nextAllowedRestartUtc is { } nextAllowed && nowUtc < nextAllowed)
        {
            return new WatchdogCheckResult(
                RestartAttempted: false,
                RestartSucceeded: false,
                ReasonCode: "watchdog_backoff_active",
                NextBackoff: nextAllowed - nowUtc,
                RestartsInWindow: _restartHistory.Count);
        }

        var started = _launcher.TryStartAgent();
        _restartHistory.Enqueue(nowUtc);

        var backoff = ComputeBackoff(_restartHistory.Count);
        _nextAllowedRestartUtc = nowUtc + backoff;

        var failureReason = !isProcessAlive ? "agent_process_exited" : "agent_heartbeat_stale";
        return new WatchdogCheckResult(
            RestartAttempted: true,
            RestartSucceeded: started,
            ReasonCode: started
                ? $"restarted_after_{failureReason}"
                : $"restart_failed_after_{failureReason}",
            NextBackoff: backoff,
            RestartsInWindow: _restartHistory.Count);
    }

    public TimeSpan ComputeBackoff(int attemptNumber)
    {
        var exponent = Math.Clamp(attemptNumber - 1, 0, 10);
        var scaledMs = _config.EffectiveBaseBackoff.TotalMilliseconds * Math.Pow(2, exponent);
        var cappedMs = Math.Min(scaledMs, _config.EffectiveMaxBackoff.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(cappedMs);
    }

    private void PruneRestartHistory(DateTimeOffset nowUtc)
    {
        var cutoff = nowUtc - _config.EffectiveRestartWindow;
        while (_restartHistory.Count > 0 && _restartHistory.Peek() < cutoff)
        {
            _restartHistory.Dequeue();
        }
    }
}

/// <summary>
/// Atomic JSON file reader/writer for AgentHeartbeat metadata.
/// </summary>
public sealed class HeartbeatFileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;

    public HeartbeatFileStore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Heartbeat file path is required.", nameof(filePath));
        _filePath = filePath;
    }

    public string FilePath => _filePath;

    public void Write(AgentHeartbeat heartbeat)
    {
        ArgumentNullException.ThrowIfNull(heartbeat);

        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var tempPath = _filePath + ".tmp";
        var json = JsonSerializer.Serialize(heartbeat, JsonOptions);
        File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, _filePath, overwrite: true);
    }

    public AgentHeartbeat? Read()
    {
        if (!File.Exists(_filePath))
            return null;

        try
        {
            var json = File.ReadAllText(_filePath);
            if (string.IsNullOrWhiteSpace(json))
                return null;

            return JsonSerializer.Deserialize<AgentHeartbeat>(json, JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
