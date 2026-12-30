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

namespace CgmLink.Api.Endpoints.Insights.HourlyAverageGlucose;

internal static class Endpoint
{
    private const string HourlyQuery = """
                                       SELECT
                                           DATEPART(HOUR, DATEADD(MINUTE, {3}, [Created])) AS Hour,
                                           AVG([GlucoseLevel]) AS AverageGlucoseLevel,
                                           COUNT(*) AS ReadingCount
                                       FROM
                                           [readings]
                                       WHERE
                                           [UserId] = {0}
                                           AND [Created] BETWEEN {1} AND {2}
                                       GROUP BY
                                           DATEPART(HOUR, DATEADD(MINUTE, {3}, [Created]));
                                       """;

    internal static async Task<Results<Ok<List<HourlyAverageGlucoseResponse>>, UnauthorizedHttpResult, ValidationProblem>>
        HandleAsync(
            [AsParameters] HourlyAverageGlucoseRequest request,
            [FromServices] IValidator<HourlyAverageGlucoseRequest> validator,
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
        var offsetMinutes = (int)to.Offset.TotalMinutes;

        var aggregates = LoadAggregates(dailyInsightsRepository, userId, from, to);
        var sums = new double[24];
        var counts = new int[24];

        AccumulateAggregates(aggregates, offsetMinutes / 60, sums, counts);
        AccumulateRawWindows(repository, userId, from, to, offsetMinutes, aggregates, sums, counts);

        var response = Enumerable.Range(0, 24)
            .Select(hour => counts[hour] > 0
                ? new HourlyAverageGlucoseResponse { Hour = hour, AverageGlucoseLevel = sums[hour] / counts[hour], ReadingCount = counts[hour] }
                : new HourlyAverageGlucoseResponse { Hour = hour, AverageGlucoseLevel = null, ReadingCount = 0 })
            .ToList();

        return TypedResults.Ok(response);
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

    private static void AccumulateAggregates(
        List<DailyInsight> aggregates, int offsetHours, double[] sums, int[] counts)
    {
        // shortcut: shifts UTC hourly buckets by whole hours (sub-hour offsets like +05:30 round to nearest hour for aggregated days)
        foreach (var bucket in aggregates.SelectMany(d => DailyInsightCalculator.ParseHourlyBuckets(d.HourlyBucketsJson)))
        {
            var localHour = ((bucket.H + offsetHours) % 24 + 24) % 24;
            sums[localHour] += bucket.S;
            counts[localHour] += bucket.C;
        }
    }

    private static void AccumulateRawWindows(
        IRepository<Reading> repository, Guid userId, DateTimeOffset from, DateTimeOffset to,
        int offsetMinutes, List<DailyInsight> aggregates, double[] sums, int[] counts)
    {
        foreach (var window in DailyInsightRange.GetUncoveredWindows(from, to, aggregates))
        {
            var rawBuckets = repository.FromSqlRaw<HourlyAverage>(
                    HourlyQuery, new FindOptions { IsAsNoTracking = true }, userId, window.From, window.To, offsetMinutes)
                .AsEnumerable()
                .Where(b => b.Hour is >= 0 and < 24 && b.ReadingCount > 0);

            foreach (var bucket in rawBuckets)
            {
                sums[bucket.Hour] += bucket.AverageGlucoseLevel * bucket.ReadingCount;
                counts[bucket.Hour] += bucket.ReadingCount;
            }
        }
    }

    internal record HourlyAverage
    {
        public int Hour { get; init; }
        public double AverageGlucoseLevel { get; init; }
        public int ReadingCount { get; init; }
    }
}
