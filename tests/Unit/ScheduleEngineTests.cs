using Aegis.Policy;
using Aegis.SharedContracts;
using Xunit;

namespace Aegis.UnitTests;

public sealed class ScheduleEngineTests
{
    private static readonly IReadOnlySet<DayOfWeek> AllDays = Enum.GetValues<DayOfWeek>().ToHashSet();

    [Fact]
    public void StartInclusive_EndExclusive_Boundaries()
    {
        var engine = new ScheduleEngine();
        engine.SetWindows([new ScheduleWindow("w1", new TimeOnly(9, 0), new TimeOnly(17, 0), AllDays, "UTC")]);

        Assert.False(engine.Evaluate(new DateTimeOffset(2026, 6, 1, 8, 59, 59, TimeSpan.Zero)).IsActive);
        Assert.True(engine.Evaluate(new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.Zero)).IsActive);
        Assert.True(engine.Evaluate(new DateTimeOffset(2026, 6, 1, 16, 59, 59, TimeSpan.Zero)).IsActive);
        Assert.False(engine.Evaluate(new DateTimeOffset(2026, 6, 1, 17, 0, 0, TimeSpan.Zero)).IsActive);
    }

    [Fact]
    public void OverlappingWindows_MergeContinuously()
    {
        var engine = new ScheduleEngine();
        engine.SetWindows([
            new ScheduleWindow("w1", new TimeOnly(9, 0), new TimeOnly(12, 0), AllDays, "UTC"),
            new ScheduleWindow("w2", new TimeOnly(11, 0), new TimeOnly(15, 0), AllDays, "UTC")
        ]);

        Assert.True(engine.Evaluate(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero)).IsActive);
        Assert.True(engine.Evaluate(new DateTimeOffset(2026, 6, 1, 14, 59, 59, TimeSpan.Zero)).IsActive);
        Assert.False(engine.Evaluate(new DateTimeOffset(2026, 6, 1, 15, 0, 0, TimeSpan.Zero)).IsActive);
    }

    [Fact]
    public void OvernightWindow_WrapsAcrossMidnight()
    {
        var sundayOnly = new HashSet<DayOfWeek> { DayOfWeek.Sunday };
        var engine = new ScheduleEngine();
        engine.SetWindows([new ScheduleWindow("overnight", new TimeOnly(22, 0), new TimeOnly(6, 0), sundayOnly, "UTC")]);

        Assert.True(engine.Evaluate(new DateTimeOffset(2026, 6, 7, 22, 0, 0, TimeSpan.Zero)).IsActive);
        Assert.True(engine.Evaluate(new DateTimeOffset(2026, 6, 8, 5, 59, 59, TimeSpan.Zero)).IsActive);
        Assert.False(engine.Evaluate(new DateTimeOffset(2026, 6, 8, 6, 0, 0, TimeSpan.Zero)).IsActive);
    }

    [Fact]
    public void DstSpringForwardGap_ShiftsForward()
    {
        var tz = ScheduleEngine.ResolveTimeZone("America/Chicago");
        // March 8, 2026: 02:00 CST -> 03:00 CDT. 02:30 local does not exist.
        var (utc, adjusted) = ScheduleEngine.ResolveLocalToUtc(new DateTime(2026, 3, 8, 2, 30, 0), tz);

        Assert.True(adjusted);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 8, 0, 0, TimeSpan.Zero), utc);
    }

    [Fact]
    public void DstFallBackFold_UsesEarlierInstant()
    {
        var tz = ScheduleEngine.ResolveTimeZone("America/Chicago");
        // Nov 1, 2026: 01:30 occurs at 06:30Z (-05:00 CDT) and 07:30Z (-06:00 CST).
        var (utc, adjusted) = ScheduleEngine.ResolveLocalToUtc(new DateTime(2026, 11, 1, 1, 30, 0), tz);

        Assert.True(adjusted);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 6, 30, 0, TimeSpan.Zero), utc);
    }

    [Fact]
    public void ClockJumpAndResume_AreDetectedAndRecomputed()
    {
        var engine = new ScheduleEngine(TimeSpan.FromMinutes(1));
        engine.SetWindows([new ScheduleWindow("w1", new TimeOnly(9, 0), new TimeOnly(17, 0), AllDays, "UTC")]);

        var t1 = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var e1 = engine.Evaluate(t1, TimeSpan.FromSeconds(5));
        Assert.True(e1.IsActive);
        Assert.False(e1.ClockJumpDetected);

        // Simulate backward clock jump
        var backward = engine.Evaluate(t1.AddMinutes(-10), TimeSpan.FromSeconds(5));
        Assert.True(backward.ClockJumpDetected);

        // Simulate sleep/resume jumping outside active window
        var resumedOutside = engine.Evaluate(t1.AddHours(8), TimeSpan.FromSeconds(5));
        Assert.True(resumedOutside.ClockJumpDetected);
        Assert.False(resumedOutside.IsActive);
    }
}
