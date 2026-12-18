using System.IO;
using System.IO.Pipes;
using System.Text;
using Aegis.Core;

namespace Aegis.UI;

internal static class ServicePipeClient
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

    public static async Task<string> SendCommandAsync(string command)
    {
        using var timeout = new CancellationTokenSource(RequestTimeout);
        await using var pipe = new NamedPipeClientStream(
            ".",
            ServiceProtocol.PipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        await pipe.ConnectAsync(timeout.Token);

        // Both wrappers leave the pipe open. The pipe itself is owned by this method.
        await using var writer = new StreamWriter(
            pipe, new UTF8Encoding(false), 1024, leaveOpen: true)
        {
            AutoFlush = true
        };
        using var reader = new StreamReader(
            pipe,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 1024,
            leaveOpen: true);

        await writer.WriteLineAsync(command.AsMemory(), timeout.Token);
        var response = await reader.ReadLineAsync(timeout.Token);
        if (string.IsNullOrWhiteSpace(response))
            throw new IOException("The Aegis service returned an empty IPC response.");

        return response;
    }
}
