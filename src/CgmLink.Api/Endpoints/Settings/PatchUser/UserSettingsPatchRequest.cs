using FluentValidation;

namespace CgmLink.Api.Endpoints.Settings.PatchUser;

public enum GlucoseUnitOfMeasurement
{
    MmolL,
    MgDl
}

public sealed class UserSettingsPatchRequest
{
    public GlucoseUnitOfMeasurement? GlucoseUnitOfMeasurement { get; init; }
    public double? LowSugarThreshold { get; init; }
    public double? HighSugarThreshold { get; init; }
    public int? DailyCalorieTarget { get; init; }
    public int? DailyCarbTarget { get; init; }
    public int? DailyProteinTarget { get; init; }
    public int? DailyFatTarget { get; init; }
    public bool? UseLinearIob { get; init; }
    public double? InsulinSensitivityFactor { get; init; }
    public double? InsulinToCarbRatio { get; init; }

    public sealed class Validator : AbstractValidator<UserSettingsPatchRequest>
    {
        public Validator()
        {
            RuleFor(x => x.InsulinSensitivityFactor)
                .Must(x => double.IsFinite(x!.Value) && x.Value > 0)
                .When(x => x.InsulinSensitivityFactor.HasValue)
                .WithMessage(Resources.ValidationMessages.InsulinSensitivityFactorGreaterThanZero);

            RuleFor(x => x.InsulinToCarbRatio)
                .Must(x => double.IsFinite(x!.Value) && x.Value > 0)
                .When(x => x.InsulinToCarbRatio.HasValue)
                .WithMessage(Resources.ValidationMessages.InsulinToCarbRatioGreaterThanZero);
        }
    }
}
