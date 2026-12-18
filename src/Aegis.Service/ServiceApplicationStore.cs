using System.Text.Json;

namespace Aegis.Service;

public static class ServiceApplicationStore
{
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "Aegis",
        "Service",
        "protected-applications.json");

    public static string[] Load()
    {
        if (!File.Exists(StorePath))
            return Array.Empty<string>();

        var paths = JsonSerializer.Deserialize<string[]>(File.ReadAllText(StorePath));
        if (paths is null)
            return Array.Empty<string>();

        return paths
            .Where(path => !string.IsNullOrWhiteSpace(path) &&
                           Path.IsPathFullyQualified(path))
            .Select(Path.GetFullPath)
            .Where(path => path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                           File.Exists(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(Aegis.Core.ServiceProtocol.MaximumApplications)
            .ToArray();
    }

    public static void Save(IEnumerable<string> executablePaths)
    {
        var directory = Path.GetDirectoryName(StorePath)!;
        Directory.CreateDirectory(directory);

        var paths = executablePaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var temporaryPath = StorePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(paths, new JsonSerializerOptions
        {
            WriteIndented = true
        }));

        File.Move(temporaryPath, StorePath, overwrite: true);
    }
}
