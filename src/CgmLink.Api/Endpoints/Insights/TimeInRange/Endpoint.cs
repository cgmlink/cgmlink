using FluentValidation;
using CgmLink.Api.Models;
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

namespace CgmLink.Api.Endpoints.Insights.TimeInRange;

internal static class Endpoint
{
    private const double HighGlucoseThresholdOffset = 3d;
    private const double MaxGlucoseLevel = double.MaxValue;

    private const string TimeInRangeQuery = @"
        WITH UserTargets AS (
            SELECT LowSugarThreshold, HighSugarThreshold
            FROM user_settings
            WHERE UserId = {0}
        ),
        TimeRanges AS (
            SELECT 
                r.Created AS startTime,
                LEAD(r.Created) OVER (ORDER BY r.Created) AS endTime,
                r.GlucoseLevel,
                ut.LowSugarThreshold,
                ut.HighSugarThreshold
            FROM readings r
            CROSS JOIN UserTargets ut
            WHERE r.UserId = {0} AND r.Created BETWEEN {1} AND {2}
        ),
        TimeInRange AS (
            SELECT 
                CASE 
                    WHEN GlucoseLevel BETWEEN 0 AND LowSugarThreshold THEN 0
                    WHEN GlucoseLevel BETWEEN HighSugarThreshold AND HighSugarThreshold + 3 THEN 2
                    When GlucoseLevel > HighSugarThreshold + {3} THEN 3
                    ELSE 1
                END AS RangeID,
                DATEDIFF(minute, startTime, endTime) AS Duration
            FROM TimeRanges
            WHERE endTime IS NOT NULL
        ),
        AllRanges AS (
            SELECT 0 AS RangeID
            UNION ALL SELECT 1
            UNION ALL SELECT 2
            UNION ALL SELECT 3
        ),
        TotalDuration AS (
            SELECT COALESCE(SUM(Duration), 0) AS Total FROM TimeInRange
        )
        SELECT 
            ar.RangeID,
            COALESCE(SUM(tir.Duration), 0) AS TotalMinutes,
            CASE WHEN td.Total > 0 THEN (COALESCE(SUM(tir.Duration), 0) * 100.0 / td.Total) ELSE 0 END AS Percentage,
            CASE 
                WHEN ar.RangeID = 0 THEN 0
                WHEN ar.RangeID = 1 THEN ut.LowSugarThreshold
                WHEN ar.RangeID = 2 THEN ut.HighSugarThreshold
                WHEN ar.RangeID = 3 THEN ut.HighSugarThreshold + {3}
            END AS RangeMin,
            CASE 
                WHEN ar.RangeID = 0 THEN ut.LowSugarThreshold
                WHEN ar.RangeID = 1 THEN ut.HighSugarThreshold
                WHEN ar.RangeID = 2 THEN ut.HighSugarThreshold + {3}
                WHEN ar.RangeID = 3 THEN {4}
            END AS RangeMax
        FROM AllRanges ar
        CROSS JOIN UserTargets ut
        CROSS JOIN TotalDuration td
        LEFT JOIN TimeInRange tir ON ar.RangeID = tir.RangeID
        GROUP BY ar.RangeID, ut.LowSugarThreshold, ut.HighSugarThreshold, td.Total
        ORDER BY ar.RangeID;";

    internal static async Task<Results<Ok<TimeInRangeResponse>, ValidationProblem, UnauthorizedHttpResult>>
        HandleAsync(
            [AsParameters] TimeInRangeRequest request,
            [FromServices] IValidator<TimeInRangeRequest> validator,
            [FromServices] ICurrentUser currentUser,
            [FromServices] IRepository<GlucoseRange> rangeRepository,
            [FromServices] IRepository<DailyInsight> dailyInsightsRepository,
            CancellationToken cancellationToken)
    {
        var userId = currentUser.GetUserId();
        var to = request.To ?? DateTimeOffset.UtcNow;
        var from = request.From ?? new DateTimeOffset(to.Date, to.Offset);

        var validationResult = await validator.ValidateAsync(request, cancellationToken).ConfigureAwait(false);
        if (!validationResult.IsValid)
        {
            return TypedResults.ValidationProblem(validationResult.ToDictionary());
        }

        var aggregates = LoadAggregates(dailyInsightsRepository, userId, from, to);
        var results = aggregates.Count == 0
            ? QueryRawRanges(rangeRepository, userId, from, to)
            : CombineRanges(rangeRepository, userId, from, to, aggregates);

        return TypedResults.Ok(new TimeInRangeResponse
        {
            To = to,
            From = from,
            Ranges = results
        });
    }

    private static List<DailyInsight> LoadAggregates(
        IRepository<DailyInsight> dailyInsightsRepository, Guid userId, DateTimeOffset from, DateTimeOffset to)
    {
        var bounds = DailyInsightRange.GetFullUtcDayBounds(from, to);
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

    private static List<GlucoseRange> QueryRawRanges(
        IRepository<GlucoseRange> rangeRepository, Guid userId, DateTimeOffset from, DateTimeOffset to)
    {
        return rangeRepository.FromSqlRaw<GlucoseRange>(
                TimeInRangeQuery, new FindOptions { IsAsNoTracking = true }, userId, from, to, HighGlucoseThresholdOffset, MaxGlucoseLevel)
            .AsEnumerable()
            .ToList();
    }

    private static List<GlucoseRange> CombineRanges(
        IRepository<GlucoseRange> rangeRepository, Guid userId, DateTimeOffset from, DateTimeOffset to, List<DailyInsight> aggregates)
    {
        var minutesByRange = new[]
        {
            aggregates.Sum(d => d.MinutesLow),
            aggregates.Sum(d => d.MinutesInRange),
            aggregates.Sum(d => d.MinutesHigh),
            aggregates.Sum(d => d.MinutesVeryHigh),
        };

        List<GlucoseRange>? templateRanges = null;
        foreach (var window in DailyInsightRange.GetUncoveredWindows(from, to, aggregates))
        {
            var rawRanges = QueryRawRanges(rangeRepository, userId, window.From, window.To);
            if (templateRanges is null && rawRanges.Count == 4)
            {
                templateRanges = rawRanges;
            }

            foreach (var range in rawRanges.Where(r => r.RangeId is >= 0 and < 4))
            {
                minutesByRange[range.RangeId] += range.TotalMinutes;
            }
        }

        templateRanges ??= LoadFallbackTemplateRanges(rangeRepository, userId);

        var totalMinutes = minutesByRange.Sum();
        return templateRanges
            .OrderBy(r => r.RangeId)
            .Select(r => new GlucoseRange
            {
                RangeId = r.RangeId,
                TotalMinutes = minutesByRange[r.RangeId],
                Percentage = totalMinutes > 0 ? minutesByRange[r.RangeId] * 100.0m / totalMinutes : 0m,
                RangeMin = r.RangeMin,
                RangeMax = r.RangeMax,
            })
            .ToList();
    }

    private static List<GlucoseRange> LoadFallbackTemplateRanges(
        IRepository<GlucoseRange> rangeRepository, Guid userId)
    {
        var thresholds = rangeRepository.FromSqlRaw<UserTargetThresholds>(
                "SELECT LowSugarThreshold, HighSugarThreshold FROM user_settings WHERE UserId = {0}",
                new FindOptions { IsAsNoTracking = true }, userId)
            .AsEnumerable()
            .FirstOrDefault();

        var low = thresholds?.LowSugarThreshold ?? DailyInsightCalculator.DefaultLowSugarThreshold;
        var high = thresholds?.HighSugarThreshold ?? DailyInsightCalculator.DefaultHighSugarThreshold;
        return
        [
            new GlucoseRange { RangeId = 0, TotalMinutes = 0, Percentage = 0m, RangeMin = 0, RangeMax = low },
            new GlucoseRange { RangeId = 1, TotalMinutes = 0, Percentage = 0m, RangeMin = low, RangeMax = high },
            new GlucoseRange { RangeId = 2, TotalMinutes = 0, Percentage = 0m, RangeMin = high, RangeMax = high + HighGlucoseThresholdOffset },
            new GlucoseRange { RangeId = 3, TotalMinutes = 0, Percentage = 0m, RangeMin = high + HighGlucoseThresholdOffset, RangeMax = MaxGlucoseLevel },
        ];
    }

    internal record UserTargetThresholds
    {
        public double LowSugarThreshold { get; init; }
        public double HighSugarThreshold { get; init; }
    }
}
