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
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Aegis Protection Service started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var pipe = CreateServerPipe();
                await pipe.WaitForConnectionAsync(stoppingToken);

                using var reader = new StreamReader(pipe);
                await using var writer = new StreamWriter(pipe) { AutoFlush = true };

                var command = await reader.ReadLineAsync(stoppingToken);
                var response = command == ServiceProtocol.StatusCommand
                    ? JsonSerializer.Serialize(new
                    {
                        ok = true,
                        service = "Aegis Protection Service",
                        state = "Running",
                        timestampUtc = DateTimeOffset.UtcNow
                    })
                    : JsonSerializer.Serialize(new
                    {
                        ok = false,
                        error = "Unsupported command"
                    });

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

        logger.LogInformation("Aegis Protection Service is stopping.");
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
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 0,
            outBufferSize: 0,
            security);
    }
}
