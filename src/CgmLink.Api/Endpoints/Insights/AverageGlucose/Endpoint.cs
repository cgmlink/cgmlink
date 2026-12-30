using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using CgmLink.Api.Services;
using CgmLink.Data.Entities;
using CgmLink.Data.Repository;
using CgmLink.Identity.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace CgmLink.Api.Endpoints.Insights.AverageGlucose;

internal static class Endpoint
{
    internal static async Task<Results<Ok<double>, ValidationProblem, UnauthorizedHttpResult>> HandleAsync(
        [AsParameters] AverageGlucoseRequest request,
        [FromServices] IValidator<AverageGlucoseRequest> validator,
        [FromServices] ICurrentUser currentUser,
        [FromServices] IRepository<Reading> repository,
        [FromServices] IRepository<DailyInsight> dailyInsightsRepository,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUser.GetUserId();

        var to = request.To ?? DateTimeOffset.UtcNow;
        var from = request.From ?? to.AddDays(-7);

        var validationResult = await validator.ValidateAsync(request, cancellationToken).ConfigureAwait(false);
        if (!validationResult.IsValid)
        {
            return TypedResults.ValidationProblem(validationResult.ToDictionary());
        }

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

        var totalSum = aggregates.Sum(d => d.SumGlucose);
        var totalCount = aggregates.Sum(d => d.ReadingCount);

        foreach (var window in DailyInsightRange.GetUncoveredWindows(from, to, aggregates))
        {
            var rawStats = repository
                .GetAll(new FindOptions { IsAsNoTracking = true })
                .Where(r => r.UserId == userId && r.Created >= window.From && r.Created <= window.To)
                .GroupBy(_ => 1)
                .Select(g => new { Sum = g.Sum(r => r.GlucoseLevel), Count = g.Count() })
                .FirstOrDefault();

            if (rawStats is not null)
            {
                totalSum += rawStats.Sum;
                totalCount += rawStats.Count;
            }
        }

        var average = totalCount > 0 ? totalSum / totalCount : 0;

        return TypedResults.Ok(average);
    }
}
