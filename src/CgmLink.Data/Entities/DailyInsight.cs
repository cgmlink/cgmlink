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
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid UserId { get; set; }

    public virtual User? User { get; set; }

    public required DateOnly DateUtc { get; set; }

    public required DateTimeOffset AggregatedAt { get; set; }

    public int ReadingCount { get; set; }

    public double SumGlucose { get; set; }

    public double M2 { get; set; }

    public int MinutesLow { get; set; }

    public int MinutesInRange { get; set; }

    public int MinutesHigh { get; set; }

    public int MinutesVeryHigh { get; set; }

    public int HypoEventCount { get; set; }

    public int LongestInRangeStreakMinutes { get; set; }

    public bool StartsInRange { get; set; }

    public bool EndsInRange { get; set; }

    public int LeadingInRangeMinutes { get; set; }

    public int TrailingInRangeMinutes { get; set; }

    public bool StartsHypo { get; set; }

    public bool EndsHypo { get; set; }

    public string? HourlyBucketsJson { get; set; }

    public decimal TotalCalories { get; set; }

    public decimal TotalCarbs { get; set; }

    public decimal TotalProtein { get; set; }

    public decimal TotalFat { get; set; }

    public bool HasFoodTreatment { get; set; }

    public decimal TotalBasalUnits { get; set; }

    public decimal TotalBolusUnits { get; set; }

    [Precision(18, 6)]
    public decimal IcrRatioSum { get; set; }

    public int IcrTreatmentCount { get; set; }
}
