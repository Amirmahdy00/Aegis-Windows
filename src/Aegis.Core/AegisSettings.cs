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

public enum CaptureHealthState
{
    Inactive = 0,
    Active = 1,
    ProtectedWindow = 2,
    QualityWarning = 3,
    Recovering = 4,
    Suspended = 5,
    Unavailable = 6
}

public enum AiEngineHealthMetadata
{
    Placeholder = 0
}

public sealed record AgentCaptureStatus(
    CaptureHealthState State,
    string Summary,
    DateTimeOffset UpdatedAtUtc,
    string? ActiveApplicationName = null,
    int? CaptureWidth = null,
    int? CaptureHeight = null,
    uint? Dpi = null,
    bool UsingWarpFallback = false,
    long DeliveredFrames = 0,
    long ProtectedFrames = 0,
    long DarkOrBlankFrames = 0,
    long TransparentFrames = 0,
    long DroppedFrames = 0,
    string? LastError = null,
    AiEngineState AiEngineState = AiEngineState.Unloaded,
    bool IsModelPresent = false,
    string? AiEngineMessage = null)
{
    public const int MaximumSummaryLength = 240;
    public const int MaximumApplicationNameLength = 128;
    public const int MaximumErrorLength = 240;

    public static AgentCaptureStatus Initial { get; } = new(
        CaptureHealthState.Inactive,
        "Waiting for a selected application.",
        DateTimeOffset.MinValue);
}

public static class AgentStatusStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    public static string StatusPath => Path.Combine(
        AegisSettingsStore.SettingsDirectory,
        "agent-status.json");

    public static AgentCaptureStatus Load()
    {
        if (!File.Exists(StatusPath))
            return AgentCaptureStatus.Initial;

        var status = JsonSerializer.Deserialize<AgentCaptureStatus>(
            File.ReadAllText(StatusPath),
            JsonOptions);

        return Sanitize(status ?? AgentCaptureStatus.Initial);
    }

    public static void Save(AgentCaptureStatus status)
    {
        var sanitized = Sanitize(status);
        Directory.CreateDirectory(AegisSettingsStore.SettingsDirectory);

        var temporaryPath = StatusPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(sanitized, JsonOptions));
        File.Move(temporaryPath, StatusPath, overwrite: true);
    }

    public static AgentCaptureStatus Sanitize(AgentCaptureStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);

        var state = Enum.IsDefined(status.State) ? status.State : CaptureHealthState.Inactive;
        var aiState = Enum.IsDefined(status.AiEngineState) ? status.AiEngineState : AiEngineState.Unloaded;
        var summary = Truncate(
            string.IsNullOrWhiteSpace(status.Summary)
                ? "Status unavailable."
                : status.Summary.Trim(),
            AgentCaptureStatus.MaximumSummaryLength);

        var appName = string.IsNullOrWhiteSpace(status.ActiveApplicationName)
            ? null
            : Truncate(
                Path.GetFileName(status.ActiveApplicationName.Trim()),
                AgentCaptureStatus.MaximumApplicationNameLength);

        var lastError = string.IsNullOrWhiteSpace(status.LastError)
            ? null
            : Truncate(status.LastError.Trim(), AgentCaptureStatus.MaximumErrorLength);

        var aiMessage = string.IsNullOrWhiteSpace(status.AiEngineMessage)
            ? null
            : Truncate(status.AiEngineMessage.Trim(), AgentCaptureStatus.MaximumSummaryLength);

        return new AgentCaptureStatus(
            state,
            summary,
            status.UpdatedAtUtc,
            appName,
            status.CaptureWidth is > 0 ? status.CaptureWidth : null,
            status.CaptureHeight is > 0 ? status.CaptureHeight : null,
            status.Dpi is > 0 ? status.Dpi : null,
            status.UsingWarpFallback,
            Math.Max(0, status.DeliveredFrames),
            Math.Max(0, status.ProtectedFrames),
            Math.Max(0, status.DarkOrBlankFrames),
            Math.Max(0, status.TransparentFrames),
            Math.Max(0, status.DroppedFrames),
            lastError,
            aiState,
            status.IsModelPresent,
            aiMessage);
    }

    private static string Truncate(string value, int maximumLength) =>
        value.Length <= maximumLength ? value : value[..maximumLength];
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