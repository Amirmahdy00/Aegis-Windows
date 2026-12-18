using System.Diagnostics;
using System.Management;
using Aegis.Core;
using Microsoft.Extensions.Logging;

namespace Aegis.Service;

public sealed class ProcessMonitor : IDisposable
{
    private const int NamesPerWatcher = 32;

    private readonly ILogger _logger;
    private readonly object _sync = new();
    private readonly List<ManagementEventWatcher> _watchers = new();
    private readonly Dictionary<uint, string> _activeProcesses = new();
    private HashSet<string> _selectedPaths = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _monitoringAvailable = true;

    public ProcessMonitor(ILogger logger)
    {
        _logger = logger;
    }

    public int SelectedApplicationCount
    {
        get { lock (_sync) return _selectedPaths.Count; }
    }

    public int ActiveProcessCount
    {
        get { lock (_sync) return _activeProcesses.Count; }
    }

    public int WatchedExecutableCount
    {
        get { lock (_sync) return _selectedPaths.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).Count(); }
    }

    public bool MonitoringEnabled => SelectedApplicationCount > 0 && _monitoringAvailable;

    public void Update(IEnumerable<string> executablePaths)
    {
        var paths = new HashSet<string>(executablePaths, StringComparer.OrdinalIgnoreCase);
        var names = paths.Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        StopWatchers();
        lock (_sync)
        {
            _selectedPaths = paths;
            _activeProcesses.Clear();
        }

        if (names.Length == 0)
        {
            _monitoringAvailable = true;
            return;
        }

        try
        {
            foreach (var group in names.Chunk(NamesPerWatcher))
            {
                var filter = string.Join(" OR ", group.Select(name =>
                    $"ProcessName = '{name!.Replace("'", "''", StringComparison.Ordinal)}'"));

                StartWatcher(new WqlEventQuery(
                    $"SELECT * FROM Win32_ProcessStartTrace WHERE {filter}"), OnProcessStarted);
                StartWatcher(new WqlEventQuery(
                    $"SELECT * FROM Win32_ProcessStopTrace WHERE {filter}"), OnProcessStopped);
            }

            _monitoringAvailable = true;
            // Register event watchers before taking the snapshot so launches during
            // the one-time scan are not silently missed.
            ScanAlreadyRunningProcesses(names);

            _logger.LogInformation(
                "Event-driven process monitoring enabled for {ExecutableCount} selected executable name(s).",
                names.Length);
        }
        catch (Exception ex)
        {
            StopWatchers();
            _monitoringAvailable = false;
            _logger.LogError(ex, "Could not start WMI process event monitoring. Selected applications remain saved but are not being monitored.");
        }
    }

    private void StartWatcher(WqlEventQuery query, EventArrivedEventHandler handler)
    {
        var watcher = new ManagementEventWatcher(query);
        watcher.EventArrived += handler;
        _watchers.Add(watcher);
        watcher.Start();
    }

    private void OnProcessStarted(object sender, EventArrivedEventArgs e)
    {
        try
        {
            var processIdValue = e.NewEvent.Properties["ProcessID"]?.Value;
            if (processIdValue is null)
                return;

            var processId = Convert.ToUInt32(processIdValue);
            string? executablePath;

            using (var process = Process.GetProcessById(checked((int)processId)))
            {
                executablePath = process.MainModule?.FileName;
            }

            if (string.IsNullOrWhiteSpace(executablePath))
                return;

            TrackProcess(processId, executablePath, "started");
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "A process-start event could not be resolved to an executable path.");
        }
    }

    private void ScanAlreadyRunningProcesses(IEnumerable<string> executableNames)
    {
        foreach (var executableName in executableNames)
        {
            var processName = Path.GetFileNameWithoutExtension(executableName);
            if (string.IsNullOrWhiteSpace(processName))
                continue;

            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(processName);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not enumerate existing processes named {ProcessName}.", processName);
                continue;
            }

            foreach (var process in processes)
            {
                using (process)
                {
                    try
                    {
                        var executablePath = process.MainModule?.FileName;
                        if (!string.IsNullOrWhiteSpace(executablePath))
                            TrackProcess(checked((uint)process.Id), executablePath, "already running");
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Could not inspect an existing process named {ProcessName}.", processName);
                    }
                }
            }
        }
    }

    private void TrackProcess(uint processId, string executablePath, string eventName)
    {
        var fullPath = Path.GetFullPath(executablePath);
        lock (_sync)
        {
            if (!_selectedPaths.Contains(fullPath))
                return;

            // Ignore duplicate start notifications and snapshot/event overlap.
            if (_activeProcesses.ContainsKey(processId))
                return;

            _activeProcesses[processId] = fullPath;
        }

        _logger.LogInformation(
            "Selected application {EventName}: {ExecutablePath} (PID {ProcessId}).",
            eventName,
            fullPath,
            processId);
    }

    private void OnProcessStopped(object sender, EventArrivedEventArgs e)
    {
        try
        {
            var processIdValue = e.NewEvent.Properties["ProcessID"]?.Value;
            if (processIdValue is null)
                return;

            var processId = Convert.ToUInt32(processIdValue);
            string? executablePath;

            lock (_sync)
            {
                if (!_activeProcesses.Remove(processId, out executablePath))
                    return;
            }

            _logger.LogInformation(
                "Selected application stopped: {ExecutablePath} (PID {ProcessId}).",
                executablePath,
                processId);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "A process-stop event could not be processed.");
        }
    }

    private void StopWatchers()
    {
        foreach (var watcher in _watchers)
        {
            try { watcher.Stop(); }
            catch (ManagementException) { }
            catch (InvalidOperationException) { }
            watcher.Dispose();
        }

        _watchers.Clear();
    }

    public void Dispose()
    {
        StopWatchers();
        lock (_sync)
        {
            _selectedPaths.Clear();
            _activeProcesses.Clear();
        }
    }
}
