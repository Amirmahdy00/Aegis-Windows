using Aegis.SharedContracts;

namespace Aegis.Policy;

public sealed record ScheduleEvaluation(
    bool IsActive,
    string? ActiveWindowId,
    bool ClockJumpDetected,
    bool DstAdjusted,
    string ReasonCode);

/// <summary>
/// Deterministic local wall-clock scheduler supporting Windows/IANA timezone IDs,
/// optional inclusive [StartDate, EndDate] date bounds,
/// start-inclusive/end-exclusive [Start, End) intervals, overlap merging, overnight wrap-around,
/// DST nonexistent-time forward shift, DST ambiguous-time earlier instant, and clock-change detection.
/// </summary>
public sealed class ScheduleEngine
{
    private readonly List<ScheduleWindow> _windows = new();
    private DateTimeOffset? _lastEvaluatedUtc;
    private TimeSpan _clockJumpThreshold = TimeSpan.FromMinutes(2);

    public ScheduleEngine(TimeSpan? clockJumpThreshold = null)
    {
        if (clockJumpThreshold is not null && clockJumpThreshold.Value > TimeSpan.Zero)
            _clockJumpThreshold = clockJumpThreshold.Value;
    }

    public void SetWindows(IEnumerable<ScheduleWindow> windows)
    {
        _windows.Clear();
        _windows.AddRange(windows);
    }

    public ScheduleEvaluation Evaluate(DateTimeOffset nowUtc, TimeSpan? expectedElapsedSinceLastTick = null)
    {
        var clockJump = false;
        if (_lastEvaluatedUtc is not null)
        {
            var actualDelta = nowUtc - _lastEvaluatedUtc.Value;
            if (actualDelta < TimeSpan.Zero)
            {
                clockJump = true;
            }
            else if (expectedElapsedSinceLastTick is not null &&
                     Math.Abs((actualDelta - expectedElapsedSinceLastTick.Value).TotalSeconds) > _clockJumpThreshold.TotalSeconds)
            {
                clockJump = true;
            }
        }
        _lastEvaluatedUtc = nowUtc;

        var intervals = new List<(DateTimeOffset StartUtc, DateTimeOffset EndUtc, string WindowId, bool DstAdjusted)>();

        foreach (var window in _windows.Where(w => w.Enabled && w.StartLocal != w.EndLocal))
        {
            var tz = ResolveTimeZone(window.TimeZoneId);
            var localNow = TimeZoneInfo.ConvertTime(nowUtc, tz).Date;

            for (var offset = -1; offset <= 1; offset++)
            {
                var anchorDate = DateOnly.FromDateTime(localNow.AddDays(offset));
                if (window.StartDate is { } startDate && anchorDate < startDate)
                    continue;
                if (window.EndDate is { } endDate && anchorDate > endDate)
                    continue;
                if (!window.DaysOfWeek.Contains(anchorDate.DayOfWeek))
                    continue;

                var startDateTime = anchorDate.ToDateTime(window.StartLocal, DateTimeKind.Unspecified);
                var endDateLocal = window.EndLocal > window.StartLocal ? anchorDate : anchorDate.AddDays(1);
                var endDateTime = endDateLocal.ToDateTime(window.EndLocal, DateTimeKind.Unspecified);

                var (startUtc, startAdjusted) = ResolveLocalToUtc(startDateTime, tz);
                var (endUtc, endAdjusted) = ResolveLocalToUtc(endDateTime, tz);

                if (startUtc < endUtc)
                {
                    intervals.Add((startUtc, endUtc, window.WindowId, startAdjusted || endAdjusted));
                }
            }
        }

        if (intervals.Count == 0)
            return new ScheduleEvaluation(false, null, clockJump, false, "no_enabled_windows");

        intervals.Sort((a, b) => a.StartUtc.CompareTo(b.StartUtc));
        var merged = new List<(DateTimeOffset StartUtc, DateTimeOffset EndUtc, string WindowId, bool DstAdjusted)>();
        var current = intervals[0];
        for (var i = 1; i < intervals.Count; i++)
        {
            var next = intervals[i];
            if (next.StartUtc <= current.EndUtc)
            {
                current = (
                    current.StartUtc,
                    next.EndUtc > current.EndUtc ? next.EndUtc : current.EndUtc,
                    current.WindowId,
                    current.DstAdjusted || next.DstAdjusted);
            }
            else
            {
                merged.Add(current);
                current = next;
            }
        }
        merged.Add(current);

        foreach (var interval in merged)
        {
            if (nowUtc >= interval.StartUtc && nowUtc < interval.EndUtc)
            {
                var reason = clockJump ? "active_with_clock_jump" : (interval.DstAdjusted ? "active_dst_adjusted" : "active");
                return new ScheduleEvaluation(true, interval.WindowId, clockJump, interval.DstAdjusted, reason);
            }
        }

        return new ScheduleEvaluation(false, null, clockJump, false, clockJump ? "inactive_with_clock_jump" : "outside_schedule");
    }

    public static (DateTimeOffset Utc, bool DstAdjusted) ResolveLocalToUtc(DateTime unspecifiedLocal, TimeZoneInfo tz)
    {
        var local = DateTime.SpecifyKind(unspecifiedLocal, DateTimeKind.Unspecified);

        if (tz.IsInvalidTime(local))
        {
            var probe = local;
            var guard = 0;
            while (tz.IsInvalidTime(probe) && guard < 240)
            {
                probe = probe.AddMinutes(1);
                guard++;
            }
            var offset = tz.GetUtcOffset(probe);
            return (new DateTimeOffset(probe, offset).ToUniversalTime(), true);
        }

        if (tz.IsAmbiguousTime(local))
        {
            var offsets = tz.GetAmbiguousTimeOffsets(local);
            var earlierInstantOffset = offsets.Max();
            return (new DateTimeOffset(local, earlierInstantOffset).ToUniversalTime(), true);
        }

        return (new DateTimeOffset(local, tz.GetUtcOffset(local)).ToUniversalTime(), false);
    }

    public static TimeZoneInfo ResolveTimeZone(string timeZoneId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(timeZoneId, out var winId))
                return TimeZoneInfo.FindSystemTimeZoneById(winId);
            if (TimeZoneInfo.TryConvertWindowsIdToIanaId(timeZoneId, out var ianaId))
                return TimeZoneInfo.FindSystemTimeZoneById(ianaId);
            throw;
        }
    }
}
