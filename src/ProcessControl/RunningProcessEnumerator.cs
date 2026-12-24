using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using Aegis.SharedContracts;

namespace Aegis.ProcessControl;

public interface IProcessEnumerator
{
    IReadOnlyList<ProcessInstanceId> EnumerateAccessibleProcesses();
}

/// <summary>
/// Read-only enumerator of running processes returning strong ProcessInstanceId metadata.
/// Performs best-effort Authenticode signer thumbprint inspection and friendly name lookup on Windows.
/// Gracefully skips elevated, protected, or exited processes without failing.
/// </summary>
public sealed class RunningProcessEnumerator : IProcessEnumerator
{
    public IReadOnlyList<ProcessInstanceId> EnumerateAccessibleProcesses()
    {
        var results = new List<ProcessInstanceId>();
        Process[] processes;

        try
        {
            processes = Process.GetProcesses();
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or Win32Exception)
        {
            return results;
        }

        foreach (var proc in processes)
        {
            try
            {
                var pid = proc.Id;
                var startTimeUtc = proc.StartTime.ToUniversalTime();
                var path = proc.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(path))
                    continue;

                var normalized = path.Trim().Replace('/', '\\').TrimEnd('\\').ToUpperInvariant();
                var signerThumbprint = TryReadSignerThumbprint(path);
                results.Add(new ProcessInstanceId(pid, new DateTimeOffset(startTimeUtc, TimeSpan.Zero), normalized, signerThumbprint));
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
            {
                // Expected for system/elevated/exited processes when running unprivileged.
            }
            finally
            {
                proc.Dispose();
            }
        }

        return results.OrderBy(p => p.ProcessId).ToList();
    }

    public static string GetFriendlyDisplayName(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            return "Unknown";

        var fallback = Path.GetFileNameWithoutExtension(executablePath);
        if (!OperatingSystem.IsWindows())
            return fallback;

        try
        {
            var info = FileVersionInfo.GetVersionInfo(executablePath);
            if (!string.IsNullOrWhiteSpace(info.FileDescription))
                return info.FileDescription.Trim();
            if (!string.IsNullOrWhiteSpace(info.ProductName))
                return info.ProductName.Trim();
        }
        catch
        {
            // Fall back to executable filename without extension.
        }

        return fallback;
    }

    public static string? TryReadSignerThumbprint(string executablePath)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(executablePath))
            return null;

        try
        {
#pragma warning disable SYSLIB0057
            using var cert = X509Certificate.CreateFromSignedFile(executablePath);
#pragma warning restore SYSLIB0057
            using var cert2 = new X509Certificate2(cert);
            return string.IsNullOrWhiteSpace(cert2.Thumbprint)
                ? null
                : cert2.Thumbprint.Trim().ToUpperInvariant();
        }
        catch
        {
            return null;
        }
    }
}
