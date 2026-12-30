using FluentValidation;
using CgmLink.Api.Services;
using CgmLink.Data;
using CgmLink.Data.Entities;
using CgmLink.Data.Repository;
using CgmLink.Identity.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CgmLink.Api.Endpoints.Insights.HypoEvents;

internal static class Endpoint
{
    internal static async Task<Results<Ok<HypoEventsResponse>, ValidationProblem, UnauthorizedHttpResult>>
        HandleAsync(
            [AsParameters] HypoEventsRequest request,
            [FromServices] IValidator<HypoEventsRequest> validator,
            [FromServices] ICurrentUser currentUser,
            [FromServices] IRepository<Reading> repository,
            [FromServices] IRepository<DailyInsight> dailyInsightsRepository,
            CancellationToken cancellationToken)
    {
        var validationResult = await validator.ValidateAsync(request, cancellationToken).ConfigureAwait(false);
        if (!validationResult.IsValid)
        {
            return TypedResults.ValidationProblem(validationResult.ToDictionary());
        }

        var userId = currentUser.GetUserId();
        var to = request.To ?? DateTimeOffset.UtcNow;
        var from = request.From ?? to.AddDays(-7);

        var query = """
                    WITH UserTargets AS (
                        SELECT LowSugarThreshold, HighSugarThreshold
                        FROM user_settings
                        WHERE UserId = {0}
                    ),
                    TimeRanges AS (
                        SELECT
                            r.Created AS StartTime,
                            LEAD(r.Created) OVER (ORDER BY r.Created) AS EndTime,
                            r.GlucoseLevel,
                            ut.LowSugarThreshold,
                            ut.HighSugarThreshold
                        FROM readings r
                        CROSS JOIN UserTargets ut
                        WHERE r.UserId = {0} AND r.Created BETWEEN {1} AND {2}
                    ),
                    Classified AS (
                        SELECT
                            StartTime,
                            DATEDIFF(minute, StartTime, EndTime) AS DurationMinutes,
                            CASE
                                WHEN GlucoseLevel < LowSugarThreshold THEN 0
                                WHEN GlucoseLevel BETWEEN LowSugarThreshold AND HighSugarThreshold THEN 1
                                ELSE 2
                            END AS RangeGroup
                        FROM TimeRanges
                        WHERE EndTime IS NOT NULL
                    ),
                    Grouped AS (
                        SELECT
                            *,
                            ROW_NUMBER() OVER (ORDER BY StartTime) - ROW_NUMBER() OVER (PARTITION BY RangeGroup ORDER BY StartTime) AS StreakKey
                        FROM Classified
                    ),
                    Episodes AS (
                        SELECT
                            RangeGroup,
                            SUM(DurationMinutes) AS TotalMinutes
                        FROM Grouped
                        GROUP BY RangeGroup, StreakKey
                    )
                    SELECT
                        (SELECT COUNT(*) FROM Episodes WHERE RangeGroup = 0) AS HypoEventCount,
                        (SELECT COALESCE(MAX(TotalMinutes), 0) FROM Episodes WHERE RangeGroup = 1) AS LongestStreakInRangeMinutes;
                    """;

        var bounds = DailyInsightRange.GetFullUtcDayBounds(from, to);
        List<DailyInsight> aggregates = [];
        if (bounds is not null)
        {
            var (firstDay, lastDay) = bounds.Value;
            aggregates = dailyInsightsRepository
                .GetAll(new FindOptions { IsAsNoTracking = true })
                .Where(d => d.UserId == userId && d.DateUtc >= firstDay && d.DateUtc <= lastDay)
                .OrderBy(d => d.DateUtc)
                .ToList();
        }

        // shortcut: streaks crossing between an aggregated UTC day and a raw partial edge day split at UTC midnight
        var (hypoEventCount, longestStreak) = DailyInsightCalculator.StitchHypoStreaks(aggregates);

        foreach (var window in DailyInsightRange.GetUncoveredWindows(from, to, aggregates))
        {
            var stats = repository.FromSqlRaw<HypoStreakStats>(query, new FindOptions { IsAsNoTracking = true }, userId, window.From, window.To)
                .AsEnumerable()
                .FirstOrDefault();

            if (stats is not null)
            {
                hypoEventCount += stats.HypoEventCount;
                if (stats.LongestStreakInRangeMinutes > longestStreak)
                {
                    longestStreak = stats.LongestStreakInRangeMinutes;
                }
            }
        }

        var response = new HypoEventsResponse
        {
            From = from,
            To = to,
            HypoEventCount = hypoEventCount,
            LongestStreakInRangeMinutes = longestStreak
        };

        return TypedResults.Ok(response);
    }

    internal record HypoStreakStats
    {
        public int HypoEventCount { get; init; }
        public int LongestStreakInRangeMinutes { get; init; }
    }
}
