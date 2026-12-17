namespace CgmLink.Api.Endpoints.Insights.Insulin;

public sealed record InsulinInsightsResponse
{
    public decimal TotalBasalUnits { get; init; }
    public decimal TotalBolusUnits { get; init; }
}
