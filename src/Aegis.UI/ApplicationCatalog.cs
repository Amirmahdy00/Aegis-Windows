using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace Aegis.UI;

public static class ApplicationCatalog
{
    private static readonly (string Name, string Executable)[] KnownBrowsers =
    [
        ("Google Chrome", "chrome.exe"),
        ("Microsoft Edge", "msedge.exe"),
        ("Mozilla Firefox", "firefox.exe"),
        ("Brave", "brave.exe"),
        ("Opera", "opera.exe")
    ];

    public static IReadOnlyList<ApplicationEntry> Discover()
    {
        var entries = new Dictionary<string, ApplicationEntry>(StringComparer.OrdinalIgnoreCase);

        AddStartMenuShortcuts(entries);
        AddUninstallRegistryEntries(entries, RegistryHive.CurrentUser, RegistryView.Default);
        AddUninstallRegistryEntries(entries, RegistryHive.LocalMachine, RegistryView.Registry64);
        AddUninstallRegistryEntries(entries, RegistryHive.LocalMachine, RegistryView.Registry32);

        AddBrowserAppPathEntries(entries, RegistryHive.CurrentUser, RegistryView.Default);
        AddBrowserAppPathEntries(entries, RegistryHive.LocalMachine, RegistryView.Registry64);
        AddBrowserAppPathEntries(entries, RegistryHive.LocalMachine, RegistryView.Registry32);
        AddKnownBrowserLocations(entries);

        return entries.Values
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static void AddStartMenuShortcuts(IDictionary<string, ApplicationEntry> entries)
    {
        var folders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)
        }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);

        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) return;

        object? shell = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            if (shell is null) return;

            dynamic shellObject = shell;
            foreach (var folder in folders)
            {
                foreach (var shortcutPath in Directory.EnumerateFiles(
                             folder, "*.lnk", SearchOption.AllDirectories))
                {
                    object? shortcut = null;
                    try
                    {
                        shortcut = shellObject.CreateShortcut(shortcutPath);
                        dynamic shortcutObject = shortcut!;
                        string target = (string)shortcutObject.TargetPath;
                        string name = Path.GetFileNameWithoutExtension(shortcutPath);
                        AddIfExecutable(entries, name, target);
                    }
                    catch
                    {
                        // Ignore broken or inaccessible shortcuts; continue catalog discovery.
                    }
                    finally
                    {
                        if (shortcut is not null && Marshal.IsComObject(shortcut))
                            Marshal.FinalReleaseComObject(shortcut);
                    }
                }
            }
        }
        catch
        {
            // Registry discovery remains available if Windows Script Host is unavailable.
        }
        finally
        {
            if (shell is not null && Marshal.IsComObject(shell))
                Marshal.FinalReleaseComObject(shell);
        }
    }

    private static void AddUninstallRegistryEntries(
        IDictionary<string, ApplicationEntry> entries,
        RegistryHive hive,
        RegistryView view)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var uninstallKey = baseKey.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");

            if (uninstallKey is null) return;

            foreach (var subKeyName in uninstallKey.GetSubKeyNames())
            {
                try
                {
                    using var appKey = uninstallKey.OpenSubKey(subKeyName);
                    if (appKey is null) continue;

                    var name = appKey.GetValue("DisplayName") as string;
                    var icon = appKey.GetValue("DisplayIcon") as string;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(icon))
                        continue;

                    AddIfExecutable(entries, name, ExtractExecutablePath(icon));
                }
                catch
                {
                    // One malformed registry entry must not stop the rest of the scan.
                }
            }
        }
        catch
        {
            // Some registry views or keys may be unavailable; continue with other sources.
        }
    }

    private static void AddBrowserAppPathEntries(
        IDictionary<string, ApplicationEntry> entries,
        RegistryHive hive,
        RegistryView view)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            foreach (var browser in KnownBrowsers)
            {
                try
                {
                    using var appPathKey = baseKey.OpenSubKey(
                        $@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{browser.Executable}");
                    var registeredPath = appPathKey?.GetValue(null) as string;
                    if (!string.IsNullOrWhiteSpace(registeredPath))
                    {
                        AddIfExecutable(entries, browser.Name, ExtractExecutablePath(registeredPath));
                    }
                }
                catch
                {
                    // Continue with other registered browsers and registry views.
                }
            }
        }
        catch
        {
            // The registry view may not exist on this Windows installation.
        }
    }

    private static void AddKnownBrowserLocations(IDictionary<string, ApplicationEntry> entries)
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        }.Where(path => !string.IsNullOrWhiteSpace(path))
         .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            AddIfExecutable(
                entries,
                "Google Chrome",
                Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe"));

            AddIfExecutable(
                entries,
                "Microsoft Edge",
                Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe"));

            AddIfExecutable(
                entries,
                "Brave",
                Path.Combine(root, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"));

            AddIfExecutable(
                entries,
                "Mozilla Firefox",
                Path.Combine(root, "Mozilla Firefox", "firefox.exe"));
        }
    }

    private static string ExtractExecutablePath(string value)
    {
        var candidate = value.Trim();
        if (candidate.StartsWith('"'))
        {
            var endQuote = candidate.IndexOf('"', 1);
            if (endQuote > 1) candidate = candidate[1..endQuote];
        }
        else
        {
            var comma = candidate.LastIndexOf(',');
            if (comma > 0) candidate = candidate[..comma].Trim();
            var arguments = candidate.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (arguments >= 0) candidate = candidate[..(arguments + 4)];
        }

        return Environment.ExpandEnvironmentVariables(candidate.Trim());
    }

    private static void AddIfExecutable(
        IDictionary<string, ApplicationEntry> entries,
        string? name,
        string? path)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var fullPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
            if (!fullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(fullPath) ||
                entries.ContainsKey(fullPath))
                return;

            entries.Add(fullPath, new ApplicationEntry(name.Trim(), fullPath));
        }
        catch
        {
            // Invalid paths are not actionable protection targets.
        }
    }
}
