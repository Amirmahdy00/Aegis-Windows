using System.Text.Json;

namespace Aegis.Core;

public enum ProtectionIntensity
{
    Light,
    Balanced,
    Strict
}

public sealed record AegisSettings(
    string[] ProtectedApplicationPaths,
    ProtectionIntensity Intensity = ProtectionIntensity.Balanced,
    bool ProtectionEnabled = true)
{
    public const int MaximumProtectedApplications = 256;

    public static AegisSettings Default { get; } = new(Array.Empty<string>());
}

public static class AegisSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string SettingsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Aegis");

    public static string SettingsPath => Path.Combine(SettingsDirectory, "settings.json");

    public static AegisSettings Load()
    {
        if (!File.Exists(SettingsPath))
            return AegisSettings.Default;

        var settings = JsonSerializer.Deserialize<AegisSettings>(
            File.ReadAllText(SettingsPath),
            JsonOptions);

        return Normalize(settings ?? AegisSettings.Default);
    }

    public static void Save(AegisSettings settings)
    {
        var normalized = Normalize(settings);
        Directory.CreateDirectory(SettingsDirectory);

        var temporaryPath = SettingsPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(normalized, JsonOptions));
        File.Move(temporaryPath, SettingsPath, overwrite: true);
    }

    public static AegisSettings Normalize(AegisSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!Enum.IsDefined(settings.Intensity))
            throw new ArgumentException("The selected protection intensity is invalid.", nameof(settings));

        var paths = settings.ProtectedApplicationPaths
            ?? throw new ArgumentException("The protected application list cannot be null.", nameof(settings));

        if (paths.Length > AegisSettings.MaximumProtectedApplications)
            throw new ArgumentException(
                $"At most {AegisSettings.MaximumProtectedApplications} applications can be selected.",
                nameof(settings));

        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                throw new ArgumentException("Every selected application must have an absolute executable path.", nameof(settings));

            var fullPath = Path.GetFullPath(path);
            if (!fullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Selected applications must be Windows executable files.", nameof(settings));

            normalized.Add(fullPath);
        }

        return settings with
        {
            ProtectedApplicationPaths = normalized
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray()
        };
    }
}

public static class SelectedApplicationMatcher
{
    public static bool IsSelected(string? executablePath, IEnumerable<string> selectedPaths)
    {
        ArgumentNullException.ThrowIfNull(selectedPaths);

        if (string.IsNullOrWhiteSpace(executablePath) ||
            !Path.IsPathFullyQualified(executablePath))
        {
            return false;
        }

        string normalizedPath;
        try
        {
            normalizedPath = Path.GetFullPath(executablePath);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }

        return selectedPaths.Any(path =>
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                return false;

            try
            {
                return string.Equals(
                    Path.GetFullPath(path),
                    normalizedPath,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                return false;
            }
        });
    }
}
