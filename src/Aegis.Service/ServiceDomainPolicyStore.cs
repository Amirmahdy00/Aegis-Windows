using System.Text.Json;
using Aegis.Core;

namespace Aegis.Service;

public static class ServiceDomainPolicyStore
{
    private const long MaximumStoreBytes = 512 * 1024;

    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "Aegis",
        "Service",
        "domain-policy.json");

    public static DomainPolicyRule[] Load()
    {
        if (!File.Exists(StorePath))
            return Array.Empty<DomainPolicyRule>();

        var info = new FileInfo(StorePath);
        if (info.Length > MaximumStoreBytes)
            throw new InvalidDataException("The saved domain policy exceeds the maximum supported size.");

        var rules = JsonSerializer.Deserialize<DomainPolicyRule[]>(File.ReadAllText(StorePath))
                    ?? Array.Empty<DomainPolicyRule>();
        return DomainPolicyRules.Normalize(rules);
    }

    public static void Save(IEnumerable<DomainPolicyRule> rules)
    {
        var normalized = DomainPolicyRules.Normalize(rules);
        var directory = Path.GetDirectoryName(StorePath)!;
        Directory.CreateDirectory(directory);

        var temporaryPath = StorePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(normalized, new JsonSerializerOptions
        {
            WriteIndented = true
        }));

        File.Move(temporaryPath, StorePath, overwrite: true);
    }
}
