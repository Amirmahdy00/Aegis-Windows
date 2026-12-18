using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Aegis.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aegis.Service;

public sealed class Worker(
    ILogger<Worker> logger) : BackgroundService
{
    private static readonly TimeSpan BrowserAgentStaleAfter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BrowserStateCleanupInterval = TimeSpan.FromSeconds(5);

    private readonly ProcessMonitor _processMonitor = new(logger);
    private readonly ConcurrentDictionary<int, BrowserAgentState> _browserAgents = new();
    private DomainPolicyEvaluator _domainPolicy = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Aegis Protection Service started.");

        RestoreSavedApplications();
        RestoreSavedDomainPolicy();
        var cleanupTask = CleanupStaleBrowserAgentsAsync(stoppingToken);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var pipe = CreateServerPipe();
                    await pipe.WaitForConnectionAsync(stoppingToken);

                    using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    requestTimeout.CancelAfter(TimeSpan.FromSeconds(15));

                    using var reader = new StreamReader(
                        pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
                        bufferSize: 1024, leaveOpen: true);
                    await using var writer = new StreamWriter(
                        pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };

                    var command = await ReadBoundedLineAsync(
                        reader,
                        ServiceProtocol.MaximumMessageLength,
                        requestTimeout.Token);
                    var response = HandleCommand(command, pipe);

                    await writer.WriteLineAsync(response.AsMemory(), requestTimeout.Token);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (OperationCanceledException)
                {
                    logger.LogWarning("Aegis IPC request exceeded the 15-second processing timeout.");
                }
                catch (InvalidDataException ex)
                {
                    logger.LogWarning(ex, "Rejected an oversized Aegis IPC request.");
                }
                catch (IOException ex)
                {
                    logger.LogWarning(ex, "Aegis IPC connection ended unexpectedly.");
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Unexpected error in Aegis IPC server.");
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                }
            }
        }
        finally
        {
            _processMonitor.Dispose();
            logger.LogInformation("Aegis Protection Service is stopping.");
        }

        await cleanupTask;
    }

    private async Task<string?> ReadBoundedLineAsync(
        StreamReader reader,
        int maximumLength,
        CancellationToken cancellationToken)
    {
        var builder = new StringBuilder(Math.Min(maximumLength, 1024));
        var buffer = new char[1024];

        while (true)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (count == 0)
                return builder.Length == 0 ? null : builder.ToString();

            for (var index = 0; index < count; index++)
            {
                var character = buffer[index];
                if (character == '\n')
                    return builder.ToString().TrimEnd('\r');

                if (builder.Length >= maximumLength)
                    throw new InvalidDataException("IPC request exceeded the maximum message length.");

                builder.Append(character);
            }
        }
    }
    private async Task CleanupStaleBrowserAgentsAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(BrowserStateCleanupInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            var cutoff = DateTimeOffset.UtcNow - BrowserAgentStaleAfter;
            foreach (var entry in _browserAgents)
            {
                if (entry.Value.LastHeartbeatUtc < cutoff &&
                    _browserAgents.TryRemove(entry.Key, out _))
                {
                    logger.LogInformation(
                        "Browser activity state expired for Windows session {SessionId}.",
                        entry.Key);
                }
            }
        }
    }

    private void RestoreSavedApplications()
    {
        try
        {
            var paths = ServiceApplicationStore.Load();
            _processMonitor.Update(paths);
            logger.LogInformation(
                "Restored {ApplicationCount} protected application(s) from persistent service storage.",
                paths.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            logger.LogError(ex, "Could not restore the saved application selection. Monitoring will start empty.");
            _processMonitor.Update(Array.Empty<string>());
        }
    }


    private void RestoreSavedDomainPolicy()
    {
        try
        {
            _domainPolicy = new DomainPolicyEvaluator(ServiceDomainPolicyStore.Load());
            logger.LogInformation(
                "Loaded {DomainRuleCount} local domain policy rule(s). Evaluation is available; network enforcement remains disabled.",
                _domainPolicy.Rules.Count);
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            _domainPolicy = new DomainPolicyEvaluator();
            logger.LogError(ex, "Could not restore the saved domain policy. Domain evaluation starts empty.");
        }
    }

    private string HandleCommand(string? command, NamedPipeServerStream pipe)
    {
        if (string.IsNullOrWhiteSpace(command) ||
            command.Length > ServiceProtocol.MaximumMessageLength)
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = "Invalid or oversized request"
            });
        }

        if (command == ServiceProtocol.StatusCommand)
        {
            return JsonSerializer.Serialize(new
            {
                ok = true,
                service = "Aegis Protection Service",
                state = "Running",
                protectedApplicationCount = _processMonitor.SelectedApplicationCount,
                monitoringEnabled = _processMonitor.MonitoringEnabled,
                activeSelectedProcessCount = _processMonitor.ActiveProcessCount,
                activeBrowserSessionCount = _browserAgents.Count,
                domainPolicyRuleCount = _domainPolicy.Rules.Count,
                domainPolicyState = "EvaluationOnly",
                domainEnforcementEnabled = false,
                timestampUtc = DateTimeOffset.UtcNow
            });
        }

        if (command == ServiceProtocol.GetDomainPolicyCommand)
        {
            if (!TryGetTrustedUiClient(pipe, out var policyReader))
            {
                return JsonSerializer.Serialize(new
                {
                    ok = false,
                    error = "Domain policy can only be read by the installed Aegis UI"
                });
            }

            using (policyReader)
            {
                return JsonSerializer.Serialize(new
                {
                    ok = true,
                    rules = _domainPolicy.Rules,
                    domainPolicyState = "EvaluationOnly",
                    domainEnforcementEnabled = false
                });
            }
        }

        var setDomainPolicyPrefix = ServiceProtocol.SetDomainPolicyCommand + " ";
        if (command.StartsWith(setDomainPolicyPrefix, StringComparison.Ordinal))
        {
            if (!TryGetTrustedUiClient(pipe, out var policyWriter))
            {
                return JsonSerializer.Serialize(new
                {
                    ok = false,
                    error = "Domain policy can only be changed by the installed Aegis UI"
                });
            }

            using (policyWriter)
            {
                try
                {
                    var rules = JsonSerializer.Deserialize<DomainPolicyRule[]>(
                        command[setDomainPolicyPrefix.Length..]);
                    if (rules is null)
                    {
                        return JsonSerializer.Serialize(new
                        {
                            ok = false,
                            error = "Domain policy payload must be a JSON array"
                        });
                    }

                    var evaluator = new DomainPolicyEvaluator(rules);
                    ServiceDomainPolicyStore.Save(evaluator.Rules);
                    _domainPolicy = evaluator;

                    logger.LogInformation(
                        "Saved {DomainRuleCount} local domain policy rule(s). Network enforcement remains disabled.",
                        evaluator.Rules.Count);

                    return JsonSerializer.Serialize(new
                    {
                        ok = true,
                        accepted = evaluator.Rules.Count,
                        domainPolicyState = "EvaluationOnly",
                        domainEnforcementEnabled = false
                    });
                }
                catch (JsonException)
                {
                    return JsonSerializer.Serialize(new
                    {
                        ok = false,
                        error = "Domain policy payload is not valid JSON"
                    });
                }
                catch (ArgumentException ex)
                {
                    return JsonSerializer.Serialize(new
                    {
                        ok = false,
                        error = ex.Message
                    });
                }
                catch (IOException ex)
                {
                    logger.LogError(ex, "Could not persist the local domain policy.");
                    return JsonSerializer.Serialize(new
                    {
                        ok = false,
                        error = "Could not save the domain policy to persistent storage"
                    });
                }
                catch (UnauthorizedAccessException ex)
                {
                    logger.LogError(ex, "Access denied while saving the local domain policy.");
                    return JsonSerializer.Serialize(new
                    {
                        ok = false,
                        error = "The service cannot write its domain policy settings"
                    });
                }
            }
        }

        var evaluateDomainPrefix = ServiceProtocol.EvaluateDomainCommand + " ";
        if (command.StartsWith(evaluateDomainPrefix, StringComparison.Ordinal))
        {
            if (!TryGetTrustedUiClient(pipe, out var policyEvaluatorClient))
            {
                return JsonSerializer.Serialize(new
                {
                    ok = false,
                    error = "Domain policy can only be evaluated by the installed Aegis UI"
                });
            }

            using (policyEvaluatorClient)
            {
                try
                {
                    var request = JsonSerializer.Deserialize<DomainPolicyEvaluationRequest>(
                        command[evaluateDomainPrefix.Length..]);
                    if (request is null || string.IsNullOrWhiteSpace(request.Host))
                    {
                        return JsonSerializer.Serialize(new
                        {
                            ok = false,
                            error = "A hostname is required for domain policy evaluation"
                        });
                    }

                    var decision = _domainPolicy.Evaluate(request.Host, request.ApplicationPath);
                    return JsonSerializer.Serialize(new
                    {
                        ok = true,
                        decision = new
                        {
                            isBlocked = decision.IsBlocked,
                            normalizedHost = decision.NormalizedHost,
                            matchedRule = decision.MatchedRule,
                            reason = decision.Reason
                        },
                        domainPolicyState = "EvaluationOnly",
                        domainEnforcementEnabled = false
                    });
                }
                catch (JsonException)
                {
                    return JsonSerializer.Serialize(new
                    {
                        ok = false,
                        error = "Domain evaluation payload is not valid JSON"
                    });
                }
            }
        }

        var browserPrefix = ServiceProtocol.BrowserActivityCommand + " ";
        if (command.StartsWith(browserPrefix, StringComparison.Ordinal))
        {
            return HandleBrowserActivity(command[browserPrefix.Length..], pipe);
        }

        var prefix = ServiceProtocol.SetApplicationsCommand + " ";
        if (!command.StartsWith(prefix, StringComparison.Ordinal))
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = "Unsupported command"
            });
        }

        if (!TryGetTrustedUiClient(pipe, out var uiClient))
        {
            logger.LogWarning("Rejected SET_APPS from an untrusted named-pipe client.");
            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = "Application selection can only be changed by the installed Aegis UI"
            });
        }

        uiClient.Dispose();

        try
        {
            var paths = JsonSerializer.Deserialize<string[]>(command[prefix.Length..]);
            if (paths is null || paths.Length > ServiceProtocol.MaximumApplications)
            {
                return JsonSerializer.Serialize(new
                {
                    ok = false,
                    error = "Application list is missing or exceeds the limit"
                });
            }

            var validated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                {
                    return JsonSerializer.Serialize(new
                    {
                        ok = false,
                        error = "Every application path must be absolute"
                    });
                }

                var fullPath = Path.GetFullPath(path);
                if (!fullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(fullPath))
                {
                    return JsonSerializer.Serialize(new
                    {
                        ok = false,
                        error = "An application path is invalid or no longer exists"
                    });
                }

                validated.Add(fullPath);
            }

            ServiceApplicationStore.Save(validated);
            _processMonitor.Update(validated);

            logger.LogInformation(
                "Received and persisted {ApplicationCount} selected application paths from the UI.",
                validated.Count);

            return JsonSerializer.Serialize(new
            {
                ok = true,
                accepted = validated.Count,
                monitoringEnabled = _processMonitor.MonitoringEnabled,
                watchedExecutableCount = _processMonitor.WatchedExecutableCount
            });
        }
        catch (JsonException)
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = "Application list payload is not valid JSON"
            });
        }
        catch (ArgumentException)
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = "Application list contains an invalid path"
            });
        }
        catch (NotSupportedException)
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = "Application list format is not supported"
            });
        }
        catch (IOException ex)
        {
            logger.LogError(ex, "Could not persist the selected application list.");
            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = "Could not save the application list to persistent storage"
            });
        }
        catch (UnauthorizedAccessException ex)
        {
            logger.LogError(ex, "Access denied while persisting the selected application list.");
            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = "The service cannot write its application settings"
            });
        }
    }

    private string HandleBrowserActivity(string payload, NamedPipeServerStream pipe)
    {
        if (!TryGetTrustedActivityAgent(pipe, out var agent, out var sessionId))
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = "Browser activity sender is not the installed Aegis Activity Agent"
            });
        }

        using (agent)
        {
            try
            {
                var message = JsonSerializer.Deserialize<BrowserActivityMessage>(payload);
                if (message is null)
                {
                    return JsonSerializer.Serialize(new { ok = false, error = "Invalid browser activity message" });
                }

                if (!message.Active)
                {
                    _browserAgents.TryRemove(sessionId, out _);
                    logger.LogDebug("Browser activity stopped for Windows session {SessionId}.", sessionId);
                    return JsonSerializer.Serialize(new { ok = true, active = false });
                }

                if (message.BrowserProcessId <= 0 ||
                    string.IsNullOrWhiteSpace(message.BrowserPath) ||
                    !Path.IsPathFullyQualified(message.BrowserPath))
                {
                    return JsonSerializer.Serialize(new { ok = false, error = "Invalid browser process identity" });
                }

                using var browser = Process.GetProcessById(message.BrowserProcessId);
                if (browser.SessionId != sessionId)
                {
                    return JsonSerializer.Serialize(new { ok = false, error = "Browser is not in the agent's Windows session" });
                }

                var actualBrowserPath = browser.MainModule?.FileName;
                var requestedBrowserPath = Path.GetFullPath(message.BrowserPath);
                if (string.IsNullOrWhiteSpace(actualBrowserPath) ||
                    !string.Equals(
                        Path.GetFullPath(actualBrowserPath),
                        requestedBrowserPath,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return JsonSerializer.Serialize(new { ok = false, error = "Browser executable identity mismatch" });
                }

                _browserAgents[sessionId] = new BrowserAgentState(
                    agent.Id,
                    browser.Id,
                    requestedBrowserPath,
                    DateTimeOffset.UtcNow);

                return JsonSerializer.Serialize(new
                {
                    ok = true,
                    active = true,
                    sessionId,
                    browserProcessId = browser.Id
                });
            }
            catch (JsonException)
            {
                return JsonSerializer.Serialize(new { ok = false, error = "Browser activity payload is not valid JSON" });
            }
            catch (ArgumentException)
            {
                return JsonSerializer.Serialize(new { ok = false, error = "Browser process is no longer available" });
            }
            catch (InvalidOperationException)
            {
                return JsonSerializer.Serialize(new { ok = false, error = "Browser process identity could not be read" });
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                logger.LogWarning(ex, "Could not verify the browser process reported by the Activity Agent.");
                return JsonSerializer.Serialize(new { ok = false, error = "Could not verify browser process identity" });
            }
            catch (UnauthorizedAccessException ex)
            {
                logger.LogWarning(ex, "Access denied while verifying browser process identity.");
                return JsonSerializer.Serialize(new { ok = false, error = "Access denied while verifying browser process identity" });
            }
        }
    }

    private bool TryGetTrustedActivityAgent(
        NamedPipeServerStream pipe,
        out Process agent,
        out int sessionId)
    {
        agent = null!;
        sessionId = 0;

        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var clientProcessId) ||
            clientProcessId == 0)
        {
            return false;
        }

        try
        {
            var candidate = Process.GetProcessById(checked((int)clientProcessId));
            var expectedPath = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory,
                "..",
                "ActivityAgent",
                "Aegis.ActivityAgent.exe"));
            var actualPath = GetProcessImagePath(candidate.Id);

            if (candidate.SessionId <= 0 ||
                string.IsNullOrWhiteSpace(actualPath) ||
                !string.Equals(Path.GetFullPath(actualPath), expectedPath, StringComparison.OrdinalIgnoreCase))
            {
                candidate.Dispose();
                return false;
            }

            agent = candidate;
            sessionId = candidate.SessionId;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
                                   System.ComponentModel.Win32Exception or
                                   UnauthorizedAccessException or System.Security.SecurityException or OverflowException)
        {
            logger.LogWarning(ex, "Could not authenticate the named-pipe client as the installed Activity Agent.");
            return false;
        }
    }

    private bool TryGetTrustedUiClient(
        NamedPipeServerStream pipe,
        out Process uiClient)
    {
        uiClient = null!;

        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var clientProcessId) ||
            clientProcessId == 0)
        {
            return false;
        }

        try
        {
            var candidate = Process.GetProcessById(checked((int)clientProcessId));
            var expectedPath = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory,
                "..",
                "UI",
                "Aegis.UI.exe"));
            var actualPath = GetProcessImagePath(candidate.Id);

            if (candidate.SessionId <= 0 ||
                string.IsNullOrWhiteSpace(actualPath) ||
                !string.Equals(
                    Path.GetFullPath(actualPath),
                    expectedPath,
                    StringComparison.OrdinalIgnoreCase))
            {
                candidate.Dispose();
                return false;
            }

            uiClient = candidate;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
                                   System.ComponentModel.Win32Exception or
                                   UnauthorizedAccessException or System.Security.SecurityException or OverflowException)
        {
            logger.LogWarning(ex, "Could not authenticate the named-pipe client as the installed Aegis UI.");
            return false;
        }
    }

    private static NamedPipeServerStream CreateServerPipe()
    {
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        var interactiveUsers = new SecurityIdentifier(WellKnownSidType.InteractiveSid, null);
        security.AddAccessRule(new PipeAccessRule(
            interactiveUsers,
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
            AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(
            ServiceProtocol.PipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            0,
            0,
            security);
    }

    private static string? GetProcessImagePath(int processId)
    {
        const uint ProcessQueryLimitedInformation = 0x1000;
        using var processHandle = OpenProcess(
            ProcessQueryLimitedInformation,
            inheritHandle: false,
            unchecked((uint)processId));

        if (processHandle.IsInvalid)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        var path = new StringBuilder(32768);
        uint pathLength = (uint)path.Capacity;
        if (!QueryFullProcessImageName(processHandle, 0, path, ref pathLength))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        return path.ToString();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(
        SafeProcessHandle process,
        uint flags,
        StringBuilder executablePath,
        ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(
        SafePipeHandle pipe,
        out uint clientProcessId);

    private sealed record BrowserAgentState(
        int AgentProcessId,
        int BrowserProcessId,
        string BrowserPath,
        DateTimeOffset LastHeartbeatUtc);
}
