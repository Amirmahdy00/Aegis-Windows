using Aegis.Policy;
using Aegis.SharedContracts;
using Aegis.Storage;
using Xunit;

namespace Aegis.UnitTests;

public sealed class ScheduleDateRangeTests
{
    private static readonly IReadOnlySet<DayOfWeek> AllDays = Enum.GetValues<DayOfWeek>().ToHashSet();

    [Fact]
    public void ScheduleEngine_RespectsInclusiveStartAndEndDate()
    {
        var engine = new ScheduleEngine();
        engine.SetWindows([
            new ScheduleWindow(
                "dated-window",
                new TimeOnly(9, 0),
                new TimeOnly(17, 0),
                AllDays,
                "UTC",
                Enabled: true,
                StartDate: new DateOnly(2026, 6, 10),
                EndDate: new DateOnly(2026, 6, 12))
        ]);

        // Before start date
        Assert.False(engine.Evaluate(new DateTimeOffset(2026, 6, 9, 12, 0, 0, TimeSpan.Zero)).IsActive);
        // On start date
        Assert.True(engine.Evaluate(new DateTimeOffset(2026, 6, 10, 12, 0, 0, TimeSpan.Zero)).IsActive);
        // On end date
        Assert.True(engine.Evaluate(new DateTimeOffset(2026, 6, 12, 12, 0, 0, TimeSpan.Zero)).IsActive);
        // After end date
        Assert.False(engine.Evaluate(new DateTimeOffset(2026, 6, 13, 12, 0, 0, TimeSpan.Zero)).IsActive);
    }

    [Fact]
    public void ScheduleWindowConfig_RoundTripsOptionalDates_AndValidatesRange()
    {
        var path = Path.Combine(Path.GetTempPath(), $"aegis-dates-{Guid.NewGuid():N}.json");
        try
        {
            var store = new JsonConfigStore(path);
            var cfg = AegisUserConfig.CreateConservativeDefaults() with
            {
                ScheduleWindows = [
                    new ScheduleWindowConfig(
                        "range",
                        "09:00",
                        "17:00",
                        [DayOfWeek.Monday, DayOfWeek.Wednesday],
                        "UTC",
                        Enabled: true,
                        StartDate: "2026-06-01",
                        EndDate: "2026-06-30")
                ]
            };

            store.Save(cfg);
            var loaded = store.Load();
            Assert.True(loaded.IsValid);
            Assert.Equal("2026-06-01", loaded.Config!.ScheduleWindows[0].StartDate);
            Assert.Equal("2026-06-30", loaded.Config.ScheduleWindows[0].EndDate);

            var domain = loaded.Config.ScheduleWindows[0].ToDomainWindow();
            Assert.Equal(new DateOnly(2026, 6, 1), domain.StartDate);
            Assert.Equal(new DateOnly(2026, 6, 30), domain.EndDate);

            var invalid = AegisUserConfig.CreateConservativeDefaults() with
            {
                ScheduleWindows = [
                    new ScheduleWindowConfig("bad", "09:00", "17:00", [DayOfWeek.Monday], "UTC", true, "2026-07-01", "2026-06-01")
                ]
            };
            Assert.NotNull(JsonConfigStore.Validate(invalid));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
