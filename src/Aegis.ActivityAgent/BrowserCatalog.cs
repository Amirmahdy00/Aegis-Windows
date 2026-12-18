using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Aegis.ActivityAgent;

internal static class BrowserCatalog
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MetadataCacheLifetime = TimeSpan.FromMinutes(15);
    private static readonly object Sync = new();
    private static DateTimeOffset _lastRefreshUtc = DateTimeOffset.MinValue;
    private static HashSet<string> _registeredExecutablePaths = new(StringComparer.OrdinalIgnoreCase);
    private static HashSet<string> _registeredProcessNames = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (bool IsBrowser, DateTimeOffset ExpiresUtc)> MetadataCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> KnownBrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "opera_gx",
        "vivaldi", "browser", "waterfox", "librewolf", "chromium",
        "thorium", "arc", "zen", "floorp", "duckduckgo", "yandex",
        "safari", "maxthon", "seamonkey", "palemoon", "iridium", "midori"
    };

    private static readonly string[] NonBrowserMetadataTokens =
    [
        "remote desktop", "webview", "web view", "updater", "update service",
        "crashpad", "crash handler", "installer", "setup", "runtime",
        "driver", "helper", "notification"
    ];

    private static readonly string[] BrowserMetadataTokens =
    [
        "microsoft edge", "google chrome", "chromium", "firefox", "brave", "opera", "vivaldi",
        "waterfox", "librewolf", "floorp", "duckduckgo", "yandex",
        "pale moon", "seamonkey", "maxthon", "iridium", "midori",
        "arc browser", "zen browser", "safari"
    ];

    public static bool IsBrowserProcess(string executablePath)
    {
        RefreshIfNeeded();

        string normalizedPath;
        try
        {
            normalizedPath = NormalizePath(executablePath);
        }
        catch (ArgumentException)
        {
            return false;
        }

        var processName = Path.GetFileNameWithoutExtension(normalizedPath);
        if (KnownBrowserProcessNames.Contains(processName) ||
            _registeredProcessNames.Contains(processName) ||
            _registeredExecutablePaths.Contains(normalizedPath))
        {
            return true;
        }

        return IsBrowserByFileMetadata(normalizedPath);
    }

    internal static bool LooksLikeBrowserMetadata(
        string? productName,
        string? fileDescription,
        string? companyName)
    {
        var metadata = string.Join(
            " ",
            productName ?? string.Empty,
            fileDescription ?? string.Empty,
            companyName ?? string.Empty);

        if (NonBrowserMetadataTokens.Any(token =>
            metadata.Contains(token, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return BrowserMetadataTokens.Any(token =>
            Regex.IsMatch(
                metadata,
                @"\\b" + Regex.Escape(token) + @"\\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
    }

    private static bool IsBrowserByFileMetadata(string executablePath)
    {
        lock (Sync)
        {
            var now = DateTimeOffset.UtcNow;
            if (MetadataCache.TryGetValue(executablePath, out var cached) &&
                cached.ExpiresUtc > now)
            {
                return cached.IsBrowser;
            }

            var isBrowser = false;
            try
            {
                var version = FileVersionInfo.GetVersionInfo(executablePath);
                isBrowser = LooksLikeBrowserMetadata(
                    version.ProductName,
                    version.FileDescription,
                    version.CompanyName);
            }
            catch (Exception ex) when (ex is ArgumentException or
                                       System.ComponentModel.Win32Exception or
                                       UnauthorizedAccessException or IOException)
            {
                Trace.WriteLine($"Aegis could not read browser executable metadata: {ex.Message}");
            }

            if (MetadataCache.Count >= 512)
            {
                foreach (var key in MetadataCache
                    .Where(entry => entry.Value.ExpiresUtc <= now)
                    .Select(entry => entry.Key)
                    .ToArray())
                {
                    MetadataCache.Remove(key);
                }

                if (MetadataCache.Count >= 512)
                    MetadataCache.Clear();
            }

            MetadataCache[executablePath] = (isBrowser, now + MetadataCacheLifetime);
            return isBrowser;
        }
    }

    private static void RefreshIfNeeded()
    {
        lock (Sync)
        {
            if (DateTimeOffset.UtcNow - _lastRefreshUtc < RefreshInterval)
                return;

            var executablePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var processNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            {
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    ReadStartMenuInternetCatalog(hive, view, executablePaths, processNames);
                }
            }

            _registeredExecutablePaths = executablePaths;
            _registeredProcessNames = processNames;
            _lastRefreshUtc = DateTimeOffset.UtcNow;
        }
    }

    private static void ReadStartMenuInternetCatalog(
        RegistryHive hive,
        RegistryView view,
        ISet<string> executablePaths,
        ISet<string> processNames)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var internetClients = baseKey.OpenSubKey(@"SOFTWARE\Clients\StartMenuInternet", writable: false);
            if (internetClients is null)
                return;

            foreach (var browserKeyName in internetClients.GetSubKeyNames())
            {
                using var browserKey = internetClients.OpenSubKey(browserKeyName, writable: false);
                using var openCommandKey = browserKey?.OpenSubKey(@"shell\open\command", writable: false);
                var command = openCommandKey?.GetValue(null) as string;
                if (string.IsNullOrWhiteSpace(command))
                    continue;

                var executablePath = ExtractExecutablePath(command);
                if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
                    continue;

                var normalizedPath = NormalizePath(executablePath);
                executablePaths.Add(normalizedPath);
                processNames.Add(Path.GetFileNameWithoutExtension(normalizedPath));
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or
                                   System.Security.SecurityException or ArgumentException)
        {
            Trace.WriteLine($"Aegis could not read the {hive}/{view} browser registration catalog: {ex.Message}");
        }
    }

    internal static string? ExtractExecutablePath(string command)
    {
        var expanded = Environment.ExpandEnvironmentVariables(command.Trim());
        string candidate;

        if (expanded.StartsWith('"'))
        {
            var closingQuote = expanded.IndexOf('"', 1);
            if (closingQuote <= 1)
                return null;

            candidate = expanded[1..closingQuote];
        }
        else
        {
            var match = Regex.Match(
                expanded,
                @"^(.+?\.exe)(?:\s|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            if (!match.Success)
                return null;

            candidate = match.Groups[1].Value;
        }

        try
        {
            return Path.IsPathFullyQualified(candidate) ? Path.GetFullPath(candidate) : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string NormalizePath(string path)
    {
        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(path))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
