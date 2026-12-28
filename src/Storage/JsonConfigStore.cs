using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aegis.SharedContracts;

namespace Aegis.Storage;

public sealed record AegisUserConfig(
    int SchemaVersion,
    bool IsPlaceholder,
    double PositiveThresholdPlaceholder,
    int ConfirmationCountPlaceholder,
    int GracePeriodMsPlaceholder,
    int MaxFrameAgeMsPlaceholder,
    int QueueCapacityPlaceholder,
    int AuditRetentionDaysPlaceholder,
    int AuditMaxEntriesPlaceholder,
    List<TargetPolicy> Targets,
    List<ScheduleWindowConfig> ScheduleWindows,
    string? ModelManifestPath = null,
    int CpuThreadLimitPlaceholder = 2,
    bool StartWithWindows = false,
    string Language = "en")
{
    public static AegisUserConfig CreateConservativeDefaults() => new(
        SchemaVersion: 1,
        IsPlaceholder: true,
        PositiveThresholdPlaceholder: 0.5,
        ConfirmationCountPlaceholder: 3,
        GracePeriodMsPlaceholder: 0,
        MaxFrameAgeMsPlaceholder: 5000,
        QueueCapacityPlaceholder: 4,
        AuditRetentionDaysPlaceholder: 14,
        AuditMaxEntriesPlaceholder: 10000,
        Targets: new List<TargetPolicy>(),
        ScheduleWindows: new List<ScheduleWindowConfig>(),
        ModelManifestPath: null,
        CpuThreadLimitPlaceholder: 2,
        StartWithWindows: false,
        Language: "en");
}

public sealed record ScheduleWindowConfig(
    string WindowId,
    string StartLocal,
    string EndLocal,
    List<DayOfWeek> DaysOfWeek,
    string TimeZoneId,
    bool Enabled = true,
    string? StartDate = null,
    string? EndDate = null)
{
    public ScheduleWindow ToDomainWindow()
    {
        if (!TimeOnly.TryParseExact(StartLocal, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start))
            throw new FormatException($"Invalid StartLocal '{StartLocal}'. Expected HH:mm.");
        if (!TimeOnly.TryParseExact(EndLocal, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
            throw new FormatException($"Invalid EndLocal '{EndLocal}'. Expected HH:mm.");
        if (start == end)
            throw new ArgumentException($"ScheduleWindow '{WindowId}' StartLocal and EndLocal cannot be equal.");

        DateOnly? startDate = null;
        if (!string.IsNullOrWhiteSpace(StartDate))
        {
            if (!DateOnly.TryParseExact(StartDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedStartDate))
                throw new FormatException($"Invalid StartDate '{StartDate}'. Expected yyyy-MM-dd.");
            startDate = parsedStartDate;
        }

        DateOnly? endDate = null;
        if (!string.IsNullOrWhiteSpace(EndDate))
        {
            if (!DateOnly.TryParseExact(EndDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedEndDate))
                throw new FormatException($"Invalid EndDate '{EndDate}'. Expected yyyy-MM-dd.");
            endDate = parsedEndDate;
        }

        if (startDate is { } s && endDate is { } e && e < s)
            throw new ArgumentException($"ScheduleWindow '{WindowId}' EndDate ({EndDate}) cannot be earlier than StartDate ({StartDate}).");

        return new ScheduleWindow(
            WindowId,
            start,
            end,
            DaysOfWeek.ToHashSet(),
            string.IsNullOrWhiteSpace(TimeZoneId) ? "UTC" : TimeZoneId,
            Enabled,
            startDate,
            endDate);
    }
}

public sealed record ConfigLoadResult(
    bool IsValid,
    AegisUserConfig? Config,
    string ReasonCode,
    string? Detail = null);

public sealed class JsonConfigStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _filePath;

    public JsonConfigStore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Config file path is required.", nameof(filePath));
        _filePath = filePath;
    }

    public string FilePath => _filePath;

    public static string NormalizeLanguage(string? language) =>
        string.Equals(language?.Trim(), "fa", StringComparison.OrdinalIgnoreCase) ? "fa" : "en";

    public ConfigLoadResult Load()
    {
        if (!File.Exists(_filePath))
        {
            return new ConfigLoadResult(
                IsValid: true,
                Config: AegisUserConfig.CreateConservativeDefaults(),
                ReasonCode: "defaults_created_in_memory");
        }

        try
        {
            var json = File.ReadAllText(_filePath);
            if (string.IsNullOrWhiteSpace(json))
                return new ConfigLoadResult(false, null, "config_empty_fail_closed", "Configuration file is empty.");

            var config = JsonSerializer.Deserialize<AegisUserConfig>(json, SerializerOptions);
            if (config is null)
                return new ConfigLoadResult(false, null, "config_null_fail_closed", "Deserialized configuration was null.");

            var normalizedLanguage = NormalizeLanguage(config.Language);
            if (!string.Equals(config.Language, normalizedLanguage, StringComparison.Ordinal))
                config = config with { Language = normalizedLanguage };

            var validationError = Validate(config);
            if (validationError is not null)
                return new ConfigLoadResult(false, null, "config_validation_failed", validationError);

            return new ConfigLoadResult(true, config, "config_loaded");
        }
        catch (JsonException ex)
        {
            return new ConfigLoadResult(false, null, "config_malformed_json_fail_closed", ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ConfigLoadResult(false, null, "config_io_error_fail_closed", ex.Message);
        }
    }

    public void EnsureDirectoryExists()
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
    }

    public void Save(AegisUserConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var error = Validate(config);
        if (error is not null)
            throw new InvalidOperationException($"Refusing to save invalid config: {error}");

        EnsureDirectoryExists();

        var tempPath = _filePath + ".tmp";
        var json = JsonSerializer.Serialize(config, SerializerOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _filePath, overwrite: true);
    }

    public AegisUserConfig AddOrUpdateTarget(AegisUserConfig current, TargetPolicy target)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(target);

        var normalized = PathNormalizer.NormalizeExecutablePath(target.NormalizedExecutablePath);
        var updated = current.Targets
            .Where(t => !string.Equals(t.PolicyId, target.PolicyId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        updated.Add(target with { NormalizedExecutablePath = normalized });

        var next = current with { Targets = updated };
        Save(next);
        return next;
    }

    public AegisUserConfig RemoveTarget(AegisUserConfig current, string policyId)
    {
        ArgumentNullException.ThrowIfNull(current);
        var updated = current.Targets
            .Where(t => !string.Equals(t.PolicyId, policyId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var next = current with { Targets = updated };
        Save(next);
        return next;
    }

    public AegisUserConfig AddOrUpdateWindow(AegisUserConfig current, ScheduleWindowConfig window)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(window);

        var updated = current.ScheduleWindows
            .Where(w => !string.Equals(w.WindowId, window.WindowId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        updated.Add(window);

        var next = current with { ScheduleWindows = updated };
        Save(next);
        return next;
    }

    public AegisUserConfig RemoveWindow(AegisUserConfig current, string windowId)
    {
        ArgumentNullException.ThrowIfNull(current);
        var updated = current.ScheduleWindows
            .Where(w => !string.Equals(w.WindowId, windowId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var next = current with { ScheduleWindows = updated };
        Save(next);
        return next;
    }

    public static string? Validate(AegisUserConfig config)
    {
        if (config.SchemaVersion <= 0)
            return "SchemaVersion must be positive.";
        if (config.PositiveThresholdPlaceholder is <= 0 or > 1.0)
            return "PositiveThresholdPlaceholder must be in (0, 1].";
        if (config.ConfirmationCountPlaceholder <= 0)
            return "ConfirmationCountPlaceholder must be positive.";
        if (config.GracePeriodMsPlaceholder < 0)
            return "GracePeriodMsPlaceholder cannot be negative.";
        if (config.MaxFrameAgeMsPlaceholder <= 0)
            return "MaxFrameAgeMsPlaceholder must be positive.";
        if (config.QueueCapacityPlaceholder <= 0)
            return "QueueCapacityPlaceholder must be positive.";
        if (config.AuditRetentionDaysPlaceholder <= 0)
            return "AuditRetentionDaysPlaceholder must be positive.";
        if (config.AuditMaxEntriesPlaceholder <= 0)
            return "AuditMaxEntriesPlaceholder must be positive.";
        if (config.CpuThreadLimitPlaceholder <= 0)
            return "CpuThreadLimitPlaceholder must be positive.";
        if (!string.IsNullOrWhiteSpace(config.Language) &&
            !string.Equals(config.Language.Trim(), "en", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(config.Language.Trim(), "fa", StringComparison.OrdinalIgnoreCase))
            return "Language must be 'en' or 'fa'.";

        foreach (var target in config.Targets)
        {
            if (string.IsNullOrWhiteSpace(target.PolicyId))
                return "Target PolicyId cannot be empty.";
            if (string.IsNullOrWhiteSpace(target.NormalizedExecutablePath))
                return $"Target '{target.PolicyId}' NormalizedExecutablePath cannot be empty.";
        }

        foreach (var window in config.ScheduleWindows)
        {
            if (string.IsNullOrWhiteSpace(window.WindowId))
                return "ScheduleWindow WindowId cannot be empty.";
            if (window.DaysOfWeek.Count == 0)
                return $"ScheduleWindow '{window.WindowId}' must specify at least one day of week.";
            try
            {
                _ = window.ToDomainWindow();
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                return ex.Message;
            }
        }

        return null;
    }
}
