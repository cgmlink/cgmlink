namespace CgmLink.Api.Endpoints.Settings.PatchUser;

public enum GlucoseUnitOfMeasurement
{
    MmolL,
    MgDl
}

public sealed class UserSettingsPatchRequest
{
    private double? _insulinSensitivityFactor;
    private double? _insulinToCarbRatio;

    internal bool HasInsulinSensitivityFactor { get; private set; }
    internal bool HasInsulinToCarbRatio { get; private set; }

    public GlucoseUnitOfMeasurement? GlucoseUnitOfMeasurement { get; init; }
    public double? LowSugarThreshold { get; init; }
    public double? HighSugarThreshold { get; init; }
    public int? DailyCalorieTarget { get; init; }
    public int? DailyCarbTarget { get; init; }
    public int? DailyProteinTarget { get; init; }
    public int? DailyFatTarget { get; init; }
    public bool? UseLinearIob { get; init; }

    public double? InsulinSensitivityFactor
    {
        get => _insulinSensitivityFactor;
        init
        {
            _insulinSensitivityFactor = value;
            HasInsulinSensitivityFactor = true;
        }
    }

    public double? InsulinToCarbRatio
    {
        get => _insulinToCarbRatio;
        init
        {
            _insulinToCarbRatio = value;
            HasInsulinToCarbRatio = true;
        }
    }
}
