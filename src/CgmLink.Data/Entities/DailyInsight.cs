using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;

namespace CgmLink.Data.Entities;

/// <summary>
/// Pre-aggregated daily summary of glucose readings, nutrition treatments, and insulin injections for insights.
/// </summary>
[ExcludeFromCodeCoverage]
[Table("daily_insights")]
[Index(nameof(UserId), nameof(DateUtc), IsUnique = true)]
public class DailyInsight
{
    /// <summary>
    /// The unique identifier for the daily insight record.
    /// </summary>
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// The id of the user this daily summary belongs to.
    /// </summary>
    public Guid UserId { get; set; }

    /// <summary>
    /// The user this daily summary belongs to.
    /// </summary>
    public virtual User? User { get; set; }

    /// <summary>
    /// The UTC calendar date summarized by this record.
    /// </summary>
    public required DateOnly DateUtc { get; set; }

    /// <summary>
    /// The UTC timestamp when this daily summary was last computed.
    /// </summary>
    public required DateTimeOffset AggregatedAt { get; set; }

    /// <summary>
    /// The total number of glucose readings recorded on this date.
    /// </summary>
    public int ReadingCount { get; set; }

    /// <summary>
    /// The sum of all glucose reading values recorded on this date.
    /// </summary>
    public double SumGlucose { get; set; }

    /// <summary>
    /// The sum of squared deviations from the daily mean, used to combine exact variance across days.
    /// </summary>
    public double M2 { get; set; }

    /// <summary>
    /// Total minutes spent below or at the user's low sugar threshold.
    /// </summary>
    public int MinutesLow { get; set; }

    /// <summary>
    /// Total minutes spent within the user's target glucose range.
    /// </summary>
    public int MinutesInRange { get; set; }

    /// <summary>
    /// Total minutes spent in the high glucose band.
    /// </summary>
    public int MinutesHigh { get; set; }

    /// <summary>
    /// Total minutes spent in the very high glucose band.
    /// </summary>
    public int MinutesVeryHigh { get; set; }

    /// <summary>
    /// The number of distinct hypoglycemic episodes on this date.
    /// </summary>
    public int HypoEventCount { get; set; }

    /// <summary>
    /// The longest contiguous in-range streak in minutes on this date.
    /// </summary>
    public int LongestInRangeStreakMinutes { get; set; }

    /// <summary>
    /// Whether the first interval of the day was within the user's target glucose range.
    /// </summary>
    public bool StartsInRange { get; set; }

    /// <summary>
    /// Whether the last interval of the day was within the user's target glucose range.
    /// </summary>
    public bool EndsInRange { get; set; }

    /// <summary>
    /// Duration in minutes of the leading in-range streak when the day starts in range.
    /// </summary>
    public int LeadingInRangeMinutes { get; set; }

    /// <summary>
    /// Duration in minutes of the trailing in-range streak when the day ends in range.
    /// </summary>
    public int TrailingInRangeMinutes { get; set; }

    /// <summary>
    /// Whether the first interval of the day was a hypoglycemic reading.
    /// </summary>
    public bool StartsHypo { get; set; }

    /// <summary>
    /// Whether the last interval of the day was a hypoglycemic reading.
    /// </summary>
    public bool EndsHypo { get; set; }

    /// <summary>
    /// Compact JSON array of UTC hourly glucose sums and counts for hourly average insights.
    /// </summary>
    public string? HourlyBucketsJson { get; set; }

    /// <summary>
    /// The total calories across all non-deleted treatments on this date.
    /// </summary>
    public decimal TotalCalories { get; set; }

    /// <summary>
    /// The total carbohydrates in grams across all non-deleted treatments on this date.
    /// </summary>
    public decimal TotalCarbs { get; set; }

    /// <summary>
    /// The total protein in grams across all non-deleted treatments on this date.
    /// </summary>
    public decimal TotalProtein { get; set; }

    /// <summary>
    /// The total fat in grams across all non-deleted treatments on this date.
    /// </summary>
    public decimal TotalFat { get; set; }

    /// <summary>
    /// Whether at least one non-deleted treatment on this date included food.
    /// </summary>
    public bool HasFoodTreatment { get; set; }

    /// <summary>
    /// The total basal insulin units administered on this date.
    /// </summary>
    public decimal TotalBasalUnits { get; set; }

    /// <summary>
    /// The total bolus insulin units administered on this date.
    /// </summary>
    public decimal TotalBolusUnits { get; set; }

    /// <summary>
    /// The sum of per-treatment insulin-to-carb ratios (carbs / bolus units) on this date.
    /// </summary>
    [Precision(18, 6)]
    public decimal IcrRatioSum { get; set; }

    /// <summary>
    /// The number of food-with-bolus treatments contributing to <see cref="IcrRatioSum"/>.
    /// </summary>
    public int IcrTreatmentCount { get; set; }
}
