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

namespace CgmLink.Api.Endpoints.Insights.GlucoseVariability;

internal static class Endpoint
{
    private const string VarianceQuery = """
                                         SELECT
                                             COUNT(*) AS ReadingCount,
                                             AVG([GlucoseLevel]) AS Mean,
                                             STDEV([GlucoseLevel]) AS StandardDeviation
                                         FROM
                                             [readings]
                                         WHERE
                                             [UserId] = {0}
                                             AND [Created] BETWEEN {1} AND {2};
                                         """;

    internal static async Task<Results<Ok<GlucoseVariabilityResponse>, ValidationProblem, UnauthorizedHttpResult>>
        HandleAsync(
            [AsParameters] GlucoseVariabilityRequest request,
            [FromServices] IValidator<GlucoseVariabilityRequest> validator,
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

        var aggregates = LoadAggregates(dailyInsightsRepository, userId, from, to);
        var (mean, standardDeviation) = aggregates.Count == 0
            ? ComputeRawStats(repository, userId, from, to)
            : ComputeCombinedStats(repository, userId, from, to, aggregates);

        var coefficientOfVariation = mean > 0 ? standardDeviation / mean * 100 : 0;

        return TypedResults.Ok(new GlucoseVariabilityResponse
        {
            From = from,
            To = to,
            StandardDeviation = standardDeviation,
            CoefficientOfVariation = coefficientOfVariation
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

    private static (double Mean, double StandardDeviation) ComputeRawStats(
        IRepository<Reading> repository, Guid userId, DateTimeOffset from, DateTimeOffset to)
    {
        var stats = repository.FromSqlRaw<VarianceStats>(VarianceQuery, new FindOptions { IsAsNoTracking = true }, userId, from, to)
            .AsEnumerable()
            .FirstOrDefault();

        return (stats?.Mean ?? 0, stats?.StandardDeviation ?? 0);
    }

    private static (double Mean, double StandardDeviation) ComputeCombinedStats(
        IRepository<Reading> repository, Guid userId, DateTimeOffset from, DateTimeOffset to, List<DailyInsight> aggregates)
    {
        var combinedCount = 0;
        var combinedSum = 0d;
        var combinedM2 = 0d;

        foreach (var day in aggregates)
        {
            (combinedCount, combinedSum, combinedM2) = DailyInsightCalculator.CombineVariance(
                combinedCount, combinedSum, combinedM2,
                day.ReadingCount, day.SumGlucose, day.M2);
        }

        foreach (var window in DailyInsightRange.GetUncoveredWindows(from, to, aggregates))
        {
            var stats = repository.FromSqlRaw<VarianceStats>(VarianceQuery, new FindOptions { IsAsNoTracking = true }, userId, window.From, window.To)
                .AsEnumerable()
                .FirstOrDefault();

            if (stats is { ReadingCount: > 0, Mean: not null })
            {
                var rawSd = stats.StandardDeviation ?? 0;
                var rawM2 = stats.ReadingCount > 1 ? (stats.ReadingCount - 1) * rawSd * rawSd : 0;
                (combinedCount, combinedSum, combinedM2) = DailyInsightCalculator.CombineVariance(
                    combinedCount, combinedSum, combinedM2,
                    stats.ReadingCount, stats.Mean.Value * stats.ReadingCount, rawM2);
            }
        }

        var mean = combinedCount > 0 ? combinedSum / combinedCount : 0;
        return (mean, DailyInsightCalculator.SampleStandardDeviation(combinedCount, combinedM2));
    }

    internal record VarianceStats
    {
        public int ReadingCount { get; init; }
        public double? Mean { get; init; }
        public double? StandardDeviation { get; init; }
    }
}
