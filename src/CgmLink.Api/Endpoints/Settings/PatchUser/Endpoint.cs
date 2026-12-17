using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CgmLink.AspNetCore.Exceptions;
using CgmLink.Data.Entities;
using CgmLink.Data.Repository;
using CgmLink.Identity.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace CgmLink.Api.Endpoints.Settings.PatchUser;

internal static class Endpoint
{
    internal static async Task<Results<NoContent, UnauthorizedHttpResult, ValidationProblem>> HandleAsync(
        [FromServices] ICurrentUser currentUser,
        [FromServices] IRepository<Data.Entities.User> userRepository,
        [FromBody] UserSettingsPatchRequest request,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.InsulinSensitivityFactor is { } isf && (!double.IsFinite(isf) || isf <= 0))
        {
            errors[nameof(request.InsulinSensitivityFactor)] = ["InsulinSensitivityFactor must be greater than 0."];
        }

        if (request.InsulinToCarbRatio is { } icr && (!double.IsFinite(icr) || icr <= 0))
        {
            errors[nameof(request.InsulinToCarbRatio)] = ["InsulinToCarbRatio must be greater than 0."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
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

        if (request.LowSugarThreshold is not null)
        {
            user.Settings.LowSugarThreshold = request.LowSugarThreshold.Value;
        }

        if (request.HighSugarThreshold is not null)
        {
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

        return TypedResults.NoContent();
    }
}