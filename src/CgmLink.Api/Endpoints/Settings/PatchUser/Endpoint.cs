using System;
using System.Threading;
using System.Threading.Tasks;
using CgmLink.AspNetCore.Exceptions;
using CgmLink.Data;
using CgmLink.Data.Entities;
using CgmLink.Data.Repository;
using CgmLink.Identity.Authentication;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CgmLink.Api.Endpoints.Settings.PatchUser;

internal static class Endpoint
{
    internal static async Task<Results<NoContent, UnauthorizedHttpResult, ValidationProblem>> HandleAsync(
        [FromServices] ICurrentUser currentUser,
        [FromServices] IRepository<Data.Entities.User> userRepository,
        [FromServices] IRepository<DailyInsight> dailyInsightsRepository,
        [FromServices] IOptions<DataServiceOptions> dataServiceOptions,
        [FromServices] IValidator<UserSettingsPatchRequest> validator,
        [FromBody] UserSettingsPatchRequest request,
        CancellationToken cancellationToken)
    {
        if (await validator.ValidateAsync(request, cancellationToken).ConfigureAwait(false) is
            { IsValid: false } validation)
        {
            return TypedResults.ValidationProblem(validation.ToDictionary());
        }

        var userId = currentUser.GetUserId();

        var user = await userRepository.FindOneAsync(s => s.Id == userId,
                new FindOptions { IsAsNoTracking = false, IsIgnoreAutoIncludes = true }, cancellationToken)
            .ConfigureAwait(false);

        if (user is null)
        {
            throw new UnauthorizedException("USER_NOT_LOGGED_IN", UnauthorizedSource.CgmLink);
        }

        if (user.Settings is null)
        {
            user.Settings = new UserSettings();
            await userRepository.UpdateAsync(user, cancellationToken).ConfigureAwait(false);
        }

        if (request.GlucoseUnitOfMeasurement is not null)
        {
            user.Settings.GlucoseUnitOfMeasurement =
                (Data.Enums.GlucoseUnitOfMeasurement)request.GlucoseUnitOfMeasurement.Value;
        }

        const double thresholdTolerance = 1e-9;
        var thresholdsChanged = false;

        if (request.LowSugarThreshold is not null)
        {
            thresholdsChanged |= Math.Abs(user.Settings.LowSugarThreshold - request.LowSugarThreshold.Value) > thresholdTolerance;
            user.Settings.LowSugarThreshold = request.LowSugarThreshold.Value;
        }

        if (request.HighSugarThreshold is not null)
        {
            thresholdsChanged |= Math.Abs(user.Settings.HighSugarThreshold - request.HighSugarThreshold.Value) > thresholdTolerance;
            user.Settings.HighSugarThreshold = request.HighSugarThreshold.Value;
        }

        if (request.DailyCalorieTarget is not null)
        {
            user.Settings.DailyCalorieTarget = request.DailyCalorieTarget.Value;
        }

        if (request.DailyCarbTarget is not null)
        {
            user.Settings.DailyCarbTarget = request.DailyCarbTarget.Value;
        }

        if (request.DailyProteinTarget is not null)
        {
            user.Settings.DailyProteinTarget = request.DailyProteinTarget.Value;
        }

        if (request.DailyFatTarget is not null)
        {
            user.Settings.DailyFatTarget = request.DailyFatTarget.Value;
        }

        if (request.UseLinearIob is not null)
        {
            user.Settings.UseLinearIob = request.UseLinearIob.Value;
        }

        if (request.InsulinSensitivityFactor is not null)
        {
            user.Settings.InsulinSensitivityFactor = request.InsulinSensitivityFactor.Value;
        }

        if (request.InsulinToCarbRatio is not null)
        {
            user.Settings.InsulinToCarbRatio = request.InsulinToCarbRatio.Value;
        }

        await userRepository.UpdateAsync(user, cancellationToken).ConfigureAwait(false);

        if (thresholdsChanged)
        {
            var cutoffDate = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(-dataServiceOptions.Value.DataAggregationAge));
            await dailyInsightsRepository.DeleteManyAsync(
                d => d.UserId == userId && d.DateUtc >= cutoffDate,
                cancellationToken).ConfigureAwait(false);
        }

        return TypedResults.NoContent();
    }
}