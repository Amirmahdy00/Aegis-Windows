using Aegis.SharedContracts;
using Aegis.Storage;
using Xunit;

namespace Aegis.UnitTests;

public sealed class AuditStoreTests
{
    [Fact]
    public void AuditEventSchema_ContainsNoSensitivePayloadFields()
    {
        var forbiddenSubstrings = new[] { "frame", "image", "pixel", "thumbnail", "title", "url", "embedding", "screenshot" };
        var propertyNames = typeof(AuditEvent).GetProperties().Select(p => p.Name.ToLowerInvariant()).ToArray();

        foreach (var forbidden in forbiddenSubstrings)
        {
            Assert.DoesNotContain(propertyNames, name => name.Contains(forbidden, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void JsonLinesAuditStore_PersistsAndPrunesByAgeAndMaxEntries()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"aegis-audit-{Guid.NewGuid():N}.jsonl");
        try
        {
            var store = new JsonLinesAuditStore(tempFile, new AuditStoreOptions(TimeSpan.FromDays(7), MaxEntries: 2));
            var now = DateTimeOffset.UtcNow;

            store.Append(new AuditEvent(Guid.NewGuid(), now.AddDays(-10), AuditEventType.ScheduleEnter, "old"));
            store.Append(new AuditEvent(Guid.NewGuid(), now.AddHours(-3), AuditEventType.ScheduleEnter, "recent1"));
            store.Append(new AuditEvent(Guid.NewGuid(), now.AddHours(-2), AuditEventType.ScheduleExit, "recent2"));
            store.Append(new AuditEvent(Guid.NewGuid(), now.AddHours(-1), AuditEventType.ModelUnavailable, "recent3"));

            var events = store.ReadAll();
            Assert.Equal(2, events.Count);
            Assert.Equal("recent2", events[0].ReasonCode);
            Assert.Equal("recent3", events[1].ReasonCode);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}
