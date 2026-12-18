using System.Text.Json;

namespace Aegis.UI;

public static class ApplicationSelectionStore
{
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Aegis",
        "protected-applications.json");

    public static HashSet<string> Load()
    {
        try
        {
            if (!File.Exists(StorePath)) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var paths = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(StorePath));
            return new HashSet<string>(
                paths ?? new List<string>(),
                StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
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
