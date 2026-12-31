using System;
using System.Collections.Generic;
using System.Linq;
using CgmLink.Data.Entities;
using CgmLink.Data.Repository;

namespace CgmLink.Api.Services;

internal static class DailyInsightRange
{
    internal readonly record struct TimeWindow(DateTimeOffset From, DateTimeOffset To);

    internal static List<DailyInsight> LoadAggregates(
        IRepository<DailyInsight> dailyInsightsRepository,
        Guid userId,
        DateTimeOffset from,
        DateTimeOffset to)
    {
        var bounds = GetFullUtcDayBounds(from, to);
        if (bounds is null)
        {
            return [];
        }

        var (firstDay, lastDay) = bounds.Value;
        return dailyInsightsRepository
            .GetAll(new FindOptions { IsAsNoTracking = true })
            .Where(d => d.UserId == userId && d.DateUtc >= firstDay && d.DateUtc <= lastDay)
            .OrderBy(d => d.DateUtc)
            .ToList();
    }

    /// <summary>
    /// Returns the inclusive range of completed UTC days strictly inside [from, to] (before todayUtc).
    /// Returns null when no completed full UTC day fits inside the requested range.
    /// </summary>
    internal static (DateOnly FirstDay, DateOnly LastDay)? GetFullUtcDayBounds(
        DateTimeOffset from,
        DateTimeOffset to,
        DateOnly? todayUtcOverride = null)
    {
        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        if (toUtc < fromUtc)
        {
            return null;
        }

        var todayUtc = todayUtcOverride ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var firstDay = fromUtc.TimeOfDay == TimeSpan.Zero
            ? DateOnly.FromDateTime(fromUtc.DateTime)
            : DateOnly.FromDateTime(fromUtc.DateTime.Date.AddDays(1));
        var lastDay = DateOnly.FromDateTime(toUtc.DateTime.Date.AddDays(-1));
        var yesterdayUtc = todayUtc.AddDays(-1);
        if (lastDay > yesterdayUtc)
        {
            lastDay = yesterdayUtc;
        }

        return firstDay <= lastDay ? (firstDay, lastDay) : null;
    }

    /// <summary>
    /// Returns the raw time windows in [from, to] not covered by the ordered daily aggregate rows.
    /// </summary>
    internal static List<TimeWindow> GetUncoveredWindows(
        DateTimeOffset from,
        DateTimeOffset to,
        IReadOnlyList<DailyInsight> orderedAggregates)
    {
        if (orderedAggregates.Count == 0)
        {
            return [new TimeWindow(from, to)];
        }

        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        var windows = new List<TimeWindow>();
        var cursor = fromUtc;

        foreach (var day in orderedAggregates)
        {
            var dayStart = new DateTimeOffset(day.DateUtc.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var dayEnd = dayStart.AddDays(1);

            if (cursor < dayStart)
            {
                windows.Add(new TimeWindow(cursor, dayStart.AddTicks(-1)));
            }

            if (dayEnd > cursor)
            {
                cursor = dayEnd;
            }
        }

        if (cursor <= toUtc)
        {
            windows.Add(new TimeWindow(cursor, toUtc));
        }

        return windows;
    }
}
