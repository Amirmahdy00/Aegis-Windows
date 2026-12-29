using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Aegis.SessionAgent;

namespace Aegis.WatchdogService;

/// <summary>
/// Runtime configuration for the transparent Aegis Watchdog Service.
/// </summary>
public sealed record WatchdogServiceOptions(
    bool ConsoleMode,
    string AgentExecutablePath,
    string HeartbeatPath,
    TimeSpan PollInterval,
    TimeSpan HeartbeatTimeout,
    int MaxRestartsPerWindow,
    TimeSpan RestartWindow,
    TimeSpan BaseBackoff,
    TimeSpan MaxBackoff)
{
    public const string DefaultServiceName = "AegisWindowsLiteWatchdog";

    public static WatchdogServiceOptions Parse(string[] args)
    {
        var consoleMode = args.Any(a => string.Equals(a, "--console", StringComparison.OrdinalIgnoreCase));
        var agentExe = GetOption(args, "--agent-exe") ?? ResolveDefaultAgentExecutablePath();
        var heartbeat = GetOption(args, "--heartbeat") ?? ResolveDefaultHeartbeatPath();
        var pollSeconds = ParsePositiveInt(GetOption(args, "--poll-seconds"), defaultValue: 5, min: 1, max: 300);
        var timeoutSeconds = ParsePositiveInt(GetOption(args, "--timeout-seconds"), defaultValue: 15, min: 3, max: 600);
        var maxRestarts = ParsePositiveInt(GetOption(args, "--max-restarts"), defaultValue: 5, min: 1, max: 50);
        var windowMinutes = ParsePositiveInt(GetOption(args, "--restart-window-minutes"), defaultValue: 10, min: 1, max: 120);
        var baseBackoffSeconds = ParsePositiveInt(GetOption(args, "--base-backoff-seconds"), defaultValue: 5, min: 1, max: 120);
        var maxBackoffSeconds = ParsePositiveInt(GetOption(args, "--max-backoff-seconds"), defaultValue: 60, min: baseBackoffSeconds, max: 600);

        return new WatchdogServiceOptions(
            ConsoleMode: consoleMode,
            AgentExecutablePath: agentExe,
            HeartbeatPath: heartbeat,
            PollInterval: TimeSpan.FromSeconds(pollSeconds),
            HeartbeatTimeout: TimeSpan.FromSeconds(timeoutSeconds),
            MaxRestartsPerWindow: maxRestarts,
            RestartWindow: TimeSpan.FromMinutes(windowMinutes),
            BaseBackoff: TimeSpan.FromSeconds(baseBackoffSeconds),
            MaxBackoff: TimeSpan.FromSeconds(maxBackoffSeconds));
    }

    public WatchdogConfig ToWatchdogConfig() => new(
        HeartbeatTimeout: HeartbeatTimeout,
        MaxRestartsPerWindow: MaxRestartsPerWindow,
        RestartWindow: RestartWindow,
        BaseBackoff: BaseBackoff,
        MaxBackoff: MaxBackoff);

    public static string ResolveDefaultAgentExecutablePath() =>
        Path.Combine(AppContext.BaseDirectory, "Aegis.DesktopGui.exe");

    public static string ResolveDefaultHeartbeatPath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
            return Path.Combine(localAppData, "AegisWindowsLite", "heartbeat.json");

        return Path.Combine(AppContext.BaseDirectory, "heartbeat.json");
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

    private static int ParsePositiveInt(string? raw, int defaultValue, int min, int max)
    {
        if (string.IsNullOrWhiteSpace(raw) || !int.TryParse(raw, out var value))
            return defaultValue;
        return Math.Clamp(value, min, max);
    }
}

/// <summary>
/// Metadata-only health probe reading heartbeat.json and checking PID liveness.
/// </summary>
public sealed class FileAndProcessHealthProbe(HeartbeatFileStore heartbeatStore) : IAgentHealthProbe
{
    private readonly HeartbeatFileStore _heartbeatStore = heartbeatStore ?? throw new ArgumentNullException(nameof(heartbeatStore));

    public AgentHeartbeat? ReadLatestHeartbeat() => _heartbeatStore.Read();

    public bool IsProcessAlive(int processId)
    {
        if (processId <= 0)
            return false;

        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }
}

/// <summary>
/// Relaunches the desktop monitoring UI cleanly.
/// Checks for an already-running process of the same executable name to prevent duplicate windows.
/// When running as a Windows Service in Session 0, uses WTS + CreateProcessAsUser so the UI
/// starts inside the active interactive console user session instead of Session 0.
/// </summary>
public sealed class InteractiveProcessLauncher : IAgentLauncher
{
    private const string AutoStartArg = "--autostart";

    private readonly string _agentExecutablePath;
    private readonly string? _workingDirectory;
    private readonly bool _useInteractiveConsoleSession;
    private readonly Action<string>? _log;

    public InteractiveProcessLauncher(
        string agentExecutablePath,
        string? workingDirectory = null,
        bool useInteractiveConsoleSession = true,
        Action<string>? log = null)
    {
        _agentExecutablePath = agentExecutablePath ?? string.Empty;
        _workingDirectory = workingDirectory;
        _useInteractiveConsoleSession = useInteractiveConsoleSession;
        _log = log;
    }

    public bool TryStartAgent()
    {
        if (string.IsNullOrWhiteSpace(_agentExecutablePath) || !File.Exists(_agentExecutablePath))
        {
            _log?.Invoke($"agent_exe_missing: '{_agentExecutablePath}'");
            return false;
        }

        if (IsAgentProcessRunning(_agentExecutablePath))
        {
            _log?.Invoke("agent_already_running_skip_spawn");
            return true;
        }

        var workingDir = string.IsNullOrWhiteSpace(_workingDirectory)
            ? Path.GetDirectoryName(_agentExecutablePath)
            : _workingDirectory;

        if (_useInteractiveConsoleSession && OperatingSystem.IsWindows())
        {
            return WindowsInteractiveSessionLauncher.TryLaunchInActiveConsoleSession(
                _agentExecutablePath,
                AutoStartArg,
                workingDir,
                _log);
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = _agentExecutablePath,
                WorkingDirectory = string.IsNullOrWhiteSpace(workingDir) ? AppContext.BaseDirectory : workingDir,
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add(AutoStartArg);
            using var started = Process.Start(startInfo);
            return started is not null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            _log?.Invoke($"direct_launch_failed: {ex.Message}");
            return false;
        }
    }

    public static bool IsAgentProcessRunning(string executablePath)
    {
        var processName = Path.GetFileNameWithoutExtension(executablePath);
        if (string.IsNullOrWhiteSpace(processName))
            return false;

        try
        {
            var processes = Process.GetProcessesByName(processName);
            var running = false;
            foreach (var proc in processes)
            {
                try
                {
                    if (!running && !proc.HasExited)
                        running = true;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                {
                    // Process exited or access restricted while inspecting.
                }
                finally
                {
                    proc.Dispose();
                }
            }
            return running;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>
/// Core loop host for Aegis.WatchdogService reusing AgentWatchdog and HeartbeatFileStore.
/// </summary>
public sealed class WatchdogServiceHost
{
    private readonly AgentWatchdog _watchdog;
    private readonly TimeSpan _pollInterval;
    private readonly Action<string>? _log;

    public WatchdogServiceHost(
        WatchdogServiceOptions options,
        IAgentHealthProbe? healthProbe = null,
        IAgentLauncher? launcher = null,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _pollInterval = options.PollInterval > TimeSpan.Zero ? options.PollInterval : TimeSpan.FromSeconds(5);
        _log = log;

        var heartbeatStore = new HeartbeatFileStore(options.HeartbeatPath);
        var probe = healthProbe ?? new FileAndProcessHealthProbe(heartbeatStore);
        var agentLauncher = launcher ?? new InteractiveProcessLauncher(
            options.AgentExecutablePath,
            useInteractiveConsoleSession: !options.ConsoleMode,
            log: log);

        _watchdog = new AgentWatchdog(options.ToWatchdogConfig(), probe, agentLauncher);
    }

    public WatchdogCheckResult RunOnce(DateTimeOffset nowUtc)
    {
        var result = _watchdog.EvaluateAndRecover(nowUtc);
        if (result.RestartAttempted || result.ReasonCode is "watchdog_max_restarts_exhausted_fail_closed" or "watchdog_backoff_active")
        {
            _log?.Invoke(
                $"watchdog_check reason={result.ReasonCode} attempted={result.RestartAttempted} " +
                $"succeeded={result.RestartSucceeded} restartsInWindow={result.RestartsInWindow} " +
                $"nextBackoffSeconds={result.NextBackoff?.TotalSeconds ?? 0:0}");
        }
        return result;
    }

    public async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        _log?.Invoke("watchdog_loop_started");
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    RunOnce(DateTimeOffset.UtcNow);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Transient I/O or probe issues must not crash the watchdog loop.
                    _log?.Invoke($"watchdog_tick_error: {ex.Message}");
                }

                await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on clean SCM stop/shutdown or Ctrl+C.
        }
        finally
        {
            _log?.Invoke("watchdog_loop_stopped");
        }
    }
}

[SupportedOSPlatform("windows")]
internal static class WindowsInteractiveSessionLauncher
{
    private const uint INVALID_SESSION_ID = 0xFFFFFFFF;
    private const uint MAXIMUM_ALLOWED = 0x02000000;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

    public static bool TryLaunchInActiveConsoleSession(string executablePath, string? arguments, string? workingDirectory, Action<string>? log)
    {
        var sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == INVALID_SESSION_ID)
        {
            log?.Invoke("no_active_console_session");
            return false;
        }

        IntPtr userToken = IntPtr.Zero;
        IntPtr primaryToken = IntPtr.Zero;
        IntPtr envBlock = IntPtr.Zero;
        var processInfo = new PROCESS_INFORMATION();

        try
        {
            if (!WTSQueryUserToken(sessionId, out userToken))
            {
                log?.Invoke($"wts_query_user_token_failed win32={Marshal.GetLastWin32Error()}");
                return false;
            }

            if (!DuplicateTokenEx(
                    userToken,
                    MAXIMUM_ALLOWED,
                    IntPtr.Zero,
                    SecurityImpersonation,
                    TokenPrimary,
                    out primaryToken))
            {
                log?.Invoke($"duplicate_token_failed win32={Marshal.GetLastWin32Error()}");
                return false;
            }

            if (!CreateEnvironmentBlock(out envBlock, primaryToken, bInherit: false))
            {
                envBlock = IntPtr.Zero;
            }

            var startupInfo = new STARTUPINFO
            {
                cb = Marshal.SizeOf<STARTUPINFO>(),
                lpDesktop = @"winsta0\default"
            };

            var commandLine = string.IsNullOrWhiteSpace(arguments)
                ? new StringBuilder($"\"{executablePath}\"")
                : new StringBuilder($"\"{executablePath}\" {arguments}");
            var flags = envBlock != IntPtr.Zero ? CREATE_UNICODE_ENVIRONMENT : 0u;

            var created = CreateProcessAsUserW(
                primaryToken,
                executablePath,
                commandLine,
                IntPtr.Zero,
                IntPtr.Zero,
                bInheritHandles: false,
                flags,
                envBlock,
                string.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory,
                ref startupInfo,
                out processInfo);

            if (!created)
            {
                log?.Invoke($"create_process_as_user_failed win32={Marshal.GetLastWin32Error()}");
                return false;
            }

            log?.Invoke($"agent_relaunched_in_session session={sessionId} pid={processInfo.dwProcessId}");
            return true;
        }
        finally
        {
            if (processInfo.hThread != IntPtr.Zero) CloseHandle(processInfo.hThread);
            if (processInfo.hProcess != IntPtr.Zero) CloseHandle(processInfo.hProcess);
            if (envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);
            if (primaryToken != IntPtr.Zero) CloseHandle(primaryToken);
            if (userToken != IntPtr.Zero) CloseHandle(userToken);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr phToken);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(
        IntPtr hExistingToken,
        uint dwDesiredAccess,
        IntPtr lpTokenAttributes,
        int impersonationLevel,
        int tokenType,
        out IntPtr phNewToken);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUserW(
        IntPtr hToken,
        string? lpApplicationName,
        StringBuilder? lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
