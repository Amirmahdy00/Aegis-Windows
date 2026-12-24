using Microsoft.Win32;

namespace Aegis.ProcessControl;

public sealed record InstalledAppEntry(
    string DisplayName,
    string NormalizedExecutablePath);

/// <summary>
/// Read-only, zero-admin Windows-gated enumerator of installed desktop apps from Uninstall registry keys.
/// Deduplicates by normalized executable path, excludes uninstallers/setup helpers, and sorts alphabetically.
/// </summary>
public static class InstalledAppsEnumerator
{
    private static readonly string[] UninstallSubKeys =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
    ];

    public static IReadOnlyList<InstalledAppEntry> EnumerateInstalledApps()
    {
        if (!OperatingSystem.IsWindows())
            return Array.Empty<InstalledAppEntry>();

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var apps = new List<InstalledAppEntry>();

        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (var subKeyPath in UninstallSubKeys)
            {
                try
                {
                    using var uninstallKey = root.OpenSubKey(subKeyPath, writable: false);
                    if (uninstallKey is null) continue;

                    foreach (var name in uninstallKey.GetSubKeyNames())
                    {
                        try
                        {
                            using var appKey = uninstallKey.OpenSubKey(name, writable: false);
                            if (appKey is null) continue;

                            var displayName = appKey.GetValue("DisplayName") as string;
                            if (string.IsNullOrWhiteSpace(displayName))
                                continue;

                            var exePath = TryResolveExecutablePath(
                                displayName.Trim(),
                                appKey.GetValue("DisplayIcon") as string,
                                appKey.GetValue("InstallLocation") as string);

                            if (string.IsNullOrWhiteSpace(exePath))
                                continue;

                            var normalized = exePath.Trim().Replace('/', '\\').TrimEnd('\\').ToUpperInvariant();
                            if (!IsCandidateAppExecutable(normalized))
                                continue;

                            if (seenPaths.Add(normalized))
                            {
                                apps.Add(new InstalledAppEntry(displayName.Trim(), normalized));
                            }
                        }
                        catch
                        {
                            // Skip individual unreadable entries without failing enumeration.
                        }
                    }
                }
                catch
                {
                    // Skip unreadable registry hives cleanly.
                }
            }
        }

        return apps
            .OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.NormalizedExecutablePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string? TryResolveExecutablePath(string displayName, string? displayIcon, string? installLocation)
    {
        var fromIcon = ParseExecutableFromDisplayIcon(displayIcon);
        if (!string.IsNullOrWhiteSpace(fromIcon) && File.Exists(fromIcon))
            return fromIcon;

        if (!string.IsNullOrWhiteSpace(installLocation))
        {
            var dir = installLocation.Trim().Trim('"');
            if (Directory.Exists(dir))
            {
                try
                {
                    var exes = Directory.EnumerateFiles(dir, "*.exe", SearchOption.TopDirectoryOnly)
                        .Where(IsCandidateAppExecutable)
                        .ToList();

                    if (exes.Count == 1)
                        return exes[0];

                    var compactName = new string(displayName.Where(char.IsLetterOrDigit).ToArray());
                    var exact = exes.FirstOrDefault(e =>
                    {
                        var stem = Path.GetFileNameWithoutExtension(e);
                        var compactStem = new string(stem.Where(char.IsLetterOrDigit).ToArray());
                        return !string.IsNullOrEmpty(compactStem) &&
                               (compactName.Contains(compactStem, StringComparison.OrdinalIgnoreCase) ||
                                compactStem.Contains(compactName, StringComparison.OrdinalIgnoreCase));
                    });
                    if (exact is not null)
                        return exact;
                }
                catch
                {
                    // Directory may be inaccessible without elevation.
                }
            }
        }

        return null;
    }

    private static string? ParseExecutableFromDisplayIcon(string? displayIcon)
    {
        if (string.IsNullOrWhiteSpace(displayIcon))
            return null;

        var raw = displayIcon.Trim();
        var commaIndex = raw.LastIndexOf(',');
        if (commaIndex > 0)
            raw = raw[..commaIndex].Trim();

        raw = raw.Trim('"');
        return raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? raw : null;
    }

    private static bool IsCandidateAppExecutable(string path)
    {
        var fileName = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        if (fileName.StartsWith("unins", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("setup", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("update", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("crashpad", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith("installer", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith("helper", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }
}
