using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Aegis.SharedContracts;

namespace Aegis.ProcessControl;

public interface IProcessEnumerator
{
    IReadOnlyList<ProcessInstanceId> EnumerateAccessibleProcesses();
}

/// <summary>
/// Read-only enumerator of running processes returning strong ProcessInstanceId metadata.
/// Uses QueryFullProcessImageNameW as a fallback when Process.MainModule is inaccessible.
/// Performs best-effort Authenticode signer thumbprint inspection and friendly name lookup on Windows.
/// Gracefully skips elevated, protected, or exited processes without failing.
/// </summary>
public sealed class RunningProcessEnumerator : IProcessEnumerator
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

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
                var path = TryGetExecutablePath(proc);
                if (string.IsNullOrWhiteSpace(path))
                    continue;

                var startTimeUtc = TryGetStartTimeUtc(proc);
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

    private static string? TryGetExecutablePath(Process proc)
    {
        try
        {
            var path = proc.MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(path))
                return path;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
        {
            // Fall through to QueryFullProcessImageNameW on Windows.
        }

        if (!OperatingSystem.IsWindows())
            return null;

        return TryQueryFullProcessImageName(proc.Id);
    }

    private static DateTime TryGetStartTimeUtc(Process proc)
    {
        try
        {
            return proc.StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
        {
            return DateTime.UnixEpoch;
        }
    }

    private static string? TryQueryFullProcessImageName(int processId)
    {
        if (processId <= 0)
            return null;

        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, processId);
        if (handle == IntPtr.Zero)
            return null;

        try
        {
            var capacity = 1024;
            var buffer = new StringBuilder(capacity);
            if (QueryFullProcessImageNameW(handle, 0, buffer, ref capacity) && capacity > 0)
                return buffer.ToString(0, capacity);

            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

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
