using System.Text.Json;

namespace Aegis.Core;

public enum CloseOutcome
{
    ClosedGracefully = 0,
    ForceClosed = 1,
    SkippedDisabled = 2,
    SkippedNotSelected = 3,
    SkippedSystemProcess = 4,
    SkippedIdentityMismatch = 5,
    SkippedAlreadyClosing = 6,
    Failed = 7
}

public sealed record ProtectionActionRecord(
    DateTimeOffset OccurredAtUtc,
    string ApplicationName,
    CloseOutcome Outcome,
    ProtectionIntensity Intensity,
    int ConsecutiveAdultFrames,
    double AverageAdultConfidence,
    TimeSpan SustainedDuration,
    string Reason)
{
    public const int MaximumEntries = 100;
    public const int MaximumApplicationNameLength = 128;
    public const int MaximumReasonLength = 240;
}

public static class ProtectionActionLogStore
{
    private static readonly object FileLock = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string LogPath => Path.Combine(
        AegisSettingsStore.SettingsDirectory,
        "actions-log.json");

    public static IReadOnlyList<ProtectionActionRecord> Load()
    {
        lock (FileLock)
        {
            if (!File.Exists(LogPath))
                return Array.Empty<ProtectionActionRecord>();

            var records = JsonSerializer.Deserialize<ProtectionActionRecord[]>(
                File.ReadAllText(LogPath),
                JsonOptions);

            if (records is null || records.Length == 0)
                return Array.Empty<ProtectionActionRecord>();

            return records
                .Take(ProtectionActionRecord.MaximumEntries)
                .Select(Sanitize)
                .ToArray();
        }
    }

    public static void Append(ProtectionActionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        lock (FileLock)
        {
            var existing = new List<ProtectionActionRecord>(ProtectionActionRecord.MaximumEntries);
            if (File.Exists(LogPath))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<ProtectionActionRecord[]>(
                        File.ReadAllText(LogPath),
                        JsonOptions);
                    if (loaded is not null)
                        existing.AddRange(loaded.Select(Sanitize));
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                {
                    // Start a clean log rather than failing protection action recording.
                }
            }

            existing.Insert(0, Sanitize(record));
            if (existing.Count > ProtectionActionRecord.MaximumEntries)
                existing.RemoveRange(
                    ProtectionActionRecord.MaximumEntries,
                    existing.Count - ProtectionActionRecord.MaximumEntries);

            Directory.CreateDirectory(AegisSettingsStore.SettingsDirectory);
            var temporaryPath = LogPath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(existing, JsonOptions));
            File.Move(temporaryPath, LogPath, overwrite: true);
        }
    }

    public static ProtectionActionRecord Sanitize(ProtectionActionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        var appName = string.IsNullOrWhiteSpace(record.ApplicationName)
            ? "unknown"
            : Truncate(
                Path.GetFileName(record.ApplicationName.Trim()),
                ProtectionActionRecord.MaximumApplicationNameLength);

        var outcome = Enum.IsDefined(record.Outcome) ? record.Outcome : CloseOutcome.Failed;
        var intensity = Enum.IsDefined(record.Intensity) ? record.Intensity : ProtectionIntensity.Balanced;
        var reason = string.IsNullOrWhiteSpace(record.Reason)
            ? "Confirmed adult content."
            : Truncate(record.Reason.Trim(), ProtectionActionRecord.MaximumReasonLength);

        var safeConfidence = double.IsFinite(record.AverageAdultConfidence)
            ? Math.Clamp(record.AverageAdultConfidence, 0d, 1d)
            : 0d;
        var safeDuration = record.SustainedDuration < TimeSpan.Zero
            ? TimeSpan.Zero
            : record.SustainedDuration;

        return new ProtectionActionRecord(
            record.OccurredAtUtc,
            appName,
            outcome,
            intensity,
            Math.Max(0, record.ConsecutiveAdultFrames),
            safeConfidence,
            safeDuration,
            reason);
    }

    private static string Truncate(string value, int maximumLength) =>
        value.Length <= maximumLength ? value : value[..maximumLength];
}