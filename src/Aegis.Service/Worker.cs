using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Aegis.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aegis.Service;

public sealed class Worker(
    ILogger<Worker> logger) : BackgroundService
{
    private readonly ProcessMonitor _processMonitor = new(logger);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Aegis Protection Service started.");

        RestoreSavedApplications();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var pipe = CreateServerPipe();
                await pipe.WaitForConnectionAsync(stoppingToken);

                using var reader = new StreamReader(pipe);
                await using var writer = new StreamWriter(pipe) { AutoFlush = true };

                var command = await reader.ReadLineAsync(stoppingToken);
                var response = HandleCommand(command);

                await writer.WriteLineAsync(response);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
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

        _processMonitor.Dispose();
        logger.LogInformation("Aegis Protection Service is stopping.");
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

    private string HandleCommand(string? command)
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
                timestampUtc = DateTimeOffset.UtcNow
            });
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
}
