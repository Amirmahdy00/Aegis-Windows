using Microsoft.Win32;

namespace Aegis.SessionAgent;

public sealed record StartupOperationResult(
    bool Succeeded,
    string ReasonCode);

public interface IStartupRegistration
{
    bool IsSupported { get; }
    bool IsEnabled(string entryName);
    StartupOperationResult SetEnabled(string entryName, string executablePath, bool enabled);
}

/// <summary>
/// Opt-in, transparent per-user startup helper using HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// No admin elevation, no stealth, no self-replicating persistence.
/// Cleanly returns unsupported on non-Windows platforms.
/// </summary>
public sealed class StartupRegistrationHelper : IStartupRegistration
{
    public const string DefaultEntryName = "AegisWindows";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public bool IsSupported => OperatingSystem.IsWindows();

    public bool IsEnabled(string entryName)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(entryName))
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(entryName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public StartupOperationResult SetEnabled(string entryName, string executablePath, bool enabled) =>
        SetEnabled(entryName, executablePath, enabled, arguments: null);

    public StartupOperationResult SetEnabled(string entryName, string executablePath, bool enabled, string? arguments)
    {
        if (!OperatingSystem.IsWindows())
            return new StartupOperationResult(false, "startup_registration_requires_windows");

        if (string.IsNullOrWhiteSpace(entryName))
            return new StartupOperationResult(false, "entry_name_required");

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null)
                return new StartupOperationResult(false, "hkcu_run_key_unavailable");

            if (enabled)
            {
                if (string.IsNullOrWhiteSpace(executablePath))
                    return new StartupOperationResult(false, "executable_path_required");

                var command = string.IsNullOrWhiteSpace(arguments)
                    ? $"\"{executablePath.Trim()}\""
                    : $"\"{executablePath.Trim()}\" {arguments.Trim()}";
                key.SetValue(entryName, command, RegistryValueKind.String);
                return new StartupOperationResult(true, "startup_enabled_hkcu");
            }

            key.DeleteValue(entryName, throwOnMissingValue: false);
            return new StartupOperationResult(true, "startup_disabled_hkcu");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return new StartupOperationResult(false, "startup_registry_error");
        }
    }
}
