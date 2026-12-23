using System.Text.Json;
using Aegis.SharedContracts;

namespace Aegis.Storage;

public interface IAuditStore
{
    void Append(AuditEvent auditEvent);
    IReadOnlyList<AuditEvent> ReadAll();
    int Prune(DateTimeOffset nowUtc);
}

public sealed record AuditStoreOptions(
    TimeSpan RetentionPeriod,
    int MaxEntries);

/// <summary>
/// Zero-dependency, thread-safe, metadata-only JSON-Lines audit store.
/// Built solely on System.Text.Json (.NET BCL). Never stores frames, window titles, URLs, thumbnails, or embeddings.
/// </summary>
public sealed class JsonLinesAuditStore : IAuditStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = false
    };

    private readonly string _filePath;
    private readonly AuditStoreOptions _options;
    private readonly object _gate = new();

    public JsonLinesAuditStore(string filePath, AuditStoreOptions options)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Audit file path is required.", nameof(filePath));
        ArgumentNullException.ThrowIfNull(options);

        _filePath = filePath;
        _options = options;

        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
    }

    public void Append(AuditEvent auditEvent)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);

        lock (_gate)
        {
            var line = JsonSerializer.Serialize(auditEvent, SerializerOptions);
            File.AppendAllText(_filePath, line + Environment.NewLine);
            PruneInternal(DateTimeOffset.UtcNow);
        }
    }

    public IReadOnlyList<AuditEvent> ReadAll()
    {
        lock (_gate)
        {
            return ReadAllInternal();
        }
    }

    public int Prune(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            return PruneInternal(nowUtc);
        }
    }

    private List<AuditEvent> ReadAllInternal()
    {
        var results = new List<AuditEvent>();
        if (!File.Exists(_filePath))
            return results;

        foreach (var line in File.ReadLines(_filePath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var item = JsonSerializer.Deserialize<AuditEvent>(line, SerializerOptions);
            if (item is not null)
                results.Add(item);
        }

        return results;
    }

    private int PruneInternal(DateTimeOffset nowUtc)
    {
        if (!File.Exists(_filePath))
            return 0;

        var existing = ReadAllInternal();
        var cutoff = nowUtc - _options.RetentionPeriod;

        var kept = existing
            .Where(e => e.TimestampUtc >= cutoff)
            .OrderBy(e => e.TimestampUtc)
            .ToList();

        if (_options.MaxEntries > 0 && kept.Count > _options.MaxEntries)
        {
            kept = kept.Skip(kept.Count - _options.MaxEntries).ToList();
        }

        var removed = existing.Count - kept.Count;
        if (removed > 0)
        {
            var tempPath = _filePath + ".tmp";
            File.WriteAllLines(tempPath, kept.Select(e => JsonSerializer.Serialize(e, SerializerOptions)));
            File.Move(tempPath, _filePath, overwrite: true);
        }

        return removed;
    }
}
