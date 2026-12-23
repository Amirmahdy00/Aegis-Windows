using System.ComponentModel;
using System.Diagnostics;
using Aegis.SharedContracts;

namespace Aegis.ProcessControl;

public interface IProcessEnumerator
{
    IReadOnlyList<ProcessInstanceId> EnumerateAccessibleProcesses();
}

/// <summary>
/// Read-only enumerator of running processes returning strong ProcessInstanceId metadata.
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
                results.Add(new ProcessInstanceId(pid, new DateTimeOffset(startTimeUtc, TimeSpan.Zero), normalized));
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
}
