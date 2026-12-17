using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CgmLink.Api.Endpoints.Insights.TotalNutrition;
using CgmLink.Api.Endpoints.Insights.AverageNutrition;
using CgmLink.Api.Endpoints.Insights.Insulin;
using CgmLink.Api.Endpoints.Insights.MealGlucose;

namespace CgmLink.Api.Services;

public interface IInsightsService
{
    Task<List<MealGlucoseResponse>> GetMealGlucoseAsync(
        Guid userId, DateTimeOffset from, DateTimeOffset to, int intervalMinutes,
        CancellationToken cancellationToken = default);

    Task<TotalNutritionResponse> GetTotalNutritionAsync(
        Guid userId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    Task<AverageNutritionResponse> GetAverageNutritionAsync(
        Guid userId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    Task<InsulinInsightsResponse> GetInsulinInsightsAsync(
        Guid userId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    Task<decimal?> GetInsulinToCarbRatioAsync(
        Guid userId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);
}
