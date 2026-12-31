using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using CgmLink.Data.Entities;
using CgmLink.Data.Enums;

namespace CgmLink.Data;

public static class DailyInsightCalculator
{
    public const double HighGlucoseThresholdOffset = 3d;
    public const double DefaultLowSugarThreshold = 4d;
    public const double DefaultHighSugarThreshold = 10d;

    public sealed record ReadingSample(DateTimeOffset Created, double GlucoseLevel);

    public sealed record TreatmentSample(
        decimal Calories,
        decimal Carbs,
        decimal Protein,
        decimal Fat,
        bool HasFood,
        InsulinType? InsulinType,
        decimal? InsulinUnits);

    public sealed record HourlyBucket(
        [property: JsonPropertyName("h")] int Hour,
        [property: JsonPropertyName("s")] double Sum,
        [property: JsonPropertyName("c")] int Count);

    public static DailyInsight Compute(
        Guid userId,
        DateOnly dateUtc,
        DateTimeOffset aggregatedAt,
        IReadOnlyList<ReadingSample> readings,
        IReadOnlyList<TreatmentSample> treatments,
        double lowThreshold,
        double highThreshold)
    {
        var ordered = readings.Count <= 1
            ? readings
            : readings.OrderBy(r => r.Created).ToList();

        var readingStats = ComputeReadingStats(ordered);
        var intervalStats = ComputeIntervalStats(ordered, lowThreshold, highThreshold);
        var treatmentStats = ComputeTreatmentStats(treatments);

        return new DailyInsight
        {
            UserId = userId,
            DateUtc = dateUtc,
            AggregatedAt = aggregatedAt,
            ReadingCount = readingStats.Count,
            SumGlucose = readingStats.SumGlucose,
            M2 = readingStats.M2,
            MinutesLow = intervalStats.MinutesLow,
            MinutesInRange = intervalStats.MinutesInRange,
            MinutesHigh = intervalStats.MinutesHigh,
            MinutesVeryHigh = intervalStats.MinutesVeryHigh,
            HypoEventCount = intervalStats.HypoEventCount,
            LongestInRangeStreakMinutes = intervalStats.LongestInRangeStreakMinutes,
            StartsInRange = intervalStats.StartsInRange,
            EndsInRange = intervalStats.EndsInRange,
            LeadingInRangeMinutes = intervalStats.LeadingInRangeMinutes,
            TrailingInRangeMinutes = intervalStats.TrailingInRangeMinutes,
            StartsHypo = intervalStats.StartsHypo,
            EndsHypo = intervalStats.EndsHypo,
            HourlyBucketsJson = readingStats.HourlyBucketsJson,
            TotalCalories = treatmentStats.TotalCalories,
            TotalCarbs = treatmentStats.TotalCarbs,
            TotalProtein = treatmentStats.TotalProtein,
            TotalFat = treatmentStats.TotalFat,
            HasFoodTreatment = treatmentStats.HasFoodTreatment,
            TotalBasalUnits = treatmentStats.TotalBasalUnits,
            TotalBolusUnits = treatmentStats.TotalBolusUnits,
            IcrRatioSum = treatmentStats.IcrRatioSum,
            IcrTreatmentCount = treatmentStats.IcrTreatmentCount,
        };
    }

    public static (int Count, double Sum, double M2) CombineVariance(
        int countA, double sumA, double m2A,
        int countB, double sumB, double m2B)
    {
        if (countA == 0)
        {
            return (countB, sumB, m2B);
        }
        if (countB == 0)
        {
            return (countA, sumA, m2A);
        }

        var totalCount = countA + countB;
        var meanA = sumA / countA;
        var meanB = sumB / countB;
        var delta = meanB - meanA;
        var combinedM2 = m2A + m2B + delta * delta * countA * countB / totalCount;
        return (totalCount, sumA + sumB, combinedM2);
    }

    public static double SampleStandardDeviation(int count, double m2)
    {
        return count > 1 && m2 > 0 ? Math.Sqrt(m2 / (count - 1)) : 0;
    }

    public static IReadOnlyList<HourlyBucket> ParseHourlyBuckets(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return [];
        }

        return JsonSerializer.Deserialize<List<HourlyBucket>>(json) ?? [];
    }

    public static (int HypoEventCount, int LongestStreakInRangeMinutes) StitchHypoStreaks(
        IReadOnlyList<DailyInsight> orderedDays)
    {
        var totalHypos = 0;
        var longestInRange = 0;
        var carryInRangeMinutes = 0;
        DateOnly? prevDate = null;
        var prevEndsInRange = false;
        var prevEndsHypo = false;

        foreach (var day in orderedDays)
        {
            if (day.ReadingCount < 2)
            {
                carryInRangeMinutes = 0;
                prevDate = null;
                prevEndsInRange = false;
                prevEndsHypo = false;
                continue;
            }

            var isConsecutive = prevDate.HasValue && day.DateUtc == prevDate.Value.AddDays(1);
            totalHypos += day.HypoEventCount;
            if (isConsecutive && prevEndsHypo && day.StartsHypo)
            {
                totalHypos--;
            }

            longestInRange = Math.Max(longestInRange, day.LongestInRangeStreakMinutes);
            carryInRangeMinutes = UpdateInRangeCarry(day, isConsecutive && prevEndsInRange, carryInRangeMinutes, ref longestInRange);

            prevDate = day.DateUtc;
            prevEndsInRange = day.EndsInRange;
            prevEndsHypo = day.EndsHypo;
        }

        return (totalHypos, longestInRange);
    }

    private static int UpdateInRangeCarry(
        DailyInsight day, bool canBridge, int carryInRangeMinutes, ref int longestInRange)
    {
        var trailingCarry = day.EndsInRange ? day.TrailingInRangeMinutes : 0;
        if (!canBridge || !day.StartsInRange)
        {
            return trailingCarry;
        }

        var bridged = carryInRangeMinutes + day.LeadingInRangeMinutes;
        longestInRange = Math.Max(longestInRange, bridged);
        return IsEntireDayInRange(day) ? bridged : trailingCarry;
    }

    private static bool IsEntireDayInRange(DailyInsight day)
    {
        return day.StartsInRange &&
               day.EndsInRange &&
               day.LeadingInRangeMinutes == day.LongestInRangeStreakMinutes &&
               day.TrailingInRangeMinutes == day.LongestInRangeStreakMinutes &&
               day.MinutesLow == 0 &&
               day.MinutesHigh == 0 &&
               day.MinutesVeryHigh == 0;
    }

    private static (int Count, double SumGlucose, double M2, string? HourlyBucketsJson) ComputeReadingStats(
        IReadOnlyList<ReadingSample> ordered)
    {
        var count = 0;
        var mean = 0d;
        var m2 = 0d;
        var sumGlucose = 0d;
        var hourSums = new double[24];
        var hourCounts = new int[24];

        foreach (var r in ordered)
        {
            count++;
            sumGlucose += r.GlucoseLevel;
            var delta = r.GlucoseLevel - mean;
            mean += delta / count;
            m2 += delta * (r.GlucoseLevel - mean);

            var hour = r.Created.UtcDateTime.Hour;
            hourSums[hour] += r.GlucoseLevel;
            hourCounts[hour]++;
        }

        var hourlyBuckets = Enumerable.Range(0, 24)
            .Where(h => hourCounts[h] > 0)
            .Select(h => new HourlyBucket(h, hourSums[h], hourCounts[h]))
            .ToList();

        var json = hourlyBuckets.Count > 0 ? JsonSerializer.Serialize(hourlyBuckets) : null;
        return (count, sumGlucose, m2, json);
    }

    private static IntervalStats ComputeIntervalStats(
        IReadOnlyList<ReadingSample> ordered, double lowThreshold, double highThreshold)
    {
        var minutesByBand = new int[4];
        var tracker = new StreakTracker();

        for (var i = 0; i < ordered.Count - 1; i++)
        {
            var duration = Math.Max(0, (int)(ordered[i + 1].Created - ordered[i].Created).TotalMinutes);
            var glucose = ordered[i].GlucoseLevel;

            minutesByBand[ClassifyTimeInRangeBand(glucose, lowThreshold, highThreshold)] += duration;
            tracker.Advance(ClassifyStreakGroup(glucose, lowThreshold, highThreshold), duration);
        }

        tracker.Finish();

        return new IntervalStats(
            minutesByBand[0],
            minutesByBand[1],
            minutesByBand[2],
            minutesByBand[3],
            tracker.HypoEventCount,
            tracker.LongestInRangeStreak,
            tracker.StartsInRange,
            tracker.EndsInRange,
            tracker.LeadingInRangeMinutes,
            tracker.TrailingInRangeMinutes,
            tracker.StartsHypo,
            tracker.EndsHypo);
    }

    private static int ClassifyTimeInRangeBand(double glucose, double lowThreshold, double highThreshold)
    {
        if (glucose >= 0 && glucose <= lowThreshold)
        {
            return 0;
        }
        if (glucose >= highThreshold && glucose <= highThreshold + HighGlucoseThresholdOffset)
        {
            return 2;
        }
        if (glucose > highThreshold + HighGlucoseThresholdOffset)
        {
            return 3;
        }
        return 1;
    }

    private static int ClassifyStreakGroup(double glucose, double lowThreshold, double highThreshold)
    {
        if (glucose < lowThreshold)
        {
            return 0;
        }
        return glucose <= highThreshold ? 1 : 2;
    }

    private static TreatmentStats ComputeTreatmentStats(IReadOnlyList<TreatmentSample> treatments)
    {
        var totalCalories = 0m;
        var totalCarbs = 0m;
        var totalProtein = 0m;
        var totalFat = 0m;
        var hasFood = false;
        var totalBasal = 0m;
        var totalBolus = 0m;
        var icrRatioSum = 0m;
        var icrCount = 0;

        foreach (var t in treatments)
        {
            totalCalories += t.Calories;
            totalCarbs += t.Carbs;
            totalProtein += t.Protein;
            totalFat += t.Fat;
            hasFood |= t.HasFood;

            AccumulateInsulin(t, ref totalBasal, ref totalBolus, ref icrRatioSum, ref icrCount);
        }

        return new TreatmentStats(totalCalories, totalCarbs, totalProtein, totalFat, hasFood, totalBasal, totalBolus, icrRatioSum, icrCount);
    }

    private static void AccumulateInsulin(
        TreatmentSample t,
        ref decimal totalBasal,
        ref decimal totalBolus,
        ref decimal icrRatioSum,
        ref int icrCount)
    {
        if (t.InsulinUnits is null || t.InsulinType is null)
        {
            return;
        }

        if (t.InsulinType == InsulinType.Basal)
        {
            totalBasal += t.InsulinUnits.Value;
            return;
        }

        if (t.InsulinType == InsulinType.Bolus)
        {
            totalBolus += t.InsulinUnits.Value;
            if (t.HasFood && t.InsulinUnits.Value > 0)
            {
                icrRatioSum += t.Carbs / t.InsulinUnits.Value;
                icrCount++;
            }
        }
    }

    private sealed class StreakTracker
    {
        private int? _prevGroup;
        private int _currentMinutes;
        private bool _inFirstStreak = true;

        public int HypoEventCount { get; private set; }
        public int LongestInRangeStreak { get; private set; }
        public bool StartsInRange { get; private set; }
        public bool EndsInRange { get; private set; }
        public int LeadingInRangeMinutes { get; private set; }
        public int TrailingInRangeMinutes { get; private set; }
        public bool StartsHypo { get; private set; }
        public bool EndsHypo { get; private set; }

        public void Advance(int group, int duration)
        {
            if (_prevGroup is null)
            {
                StartsHypo = group == 0;
                StartsInRange = group == 1;
                _prevGroup = group;
                _currentMinutes = duration;
                if (group == 0)
                {
                    HypoEventCount = 1;
                }
                return;
            }

            if (group == _prevGroup)
            {
                _currentMinutes += duration;
                return;
            }

            ClosePreviousInRangeStreak();
            _inFirstStreak = false;
            _prevGroup = group;
            _currentMinutes = duration;
            if (group == 0)
            {
                HypoEventCount++;
            }
        }

        public void Finish()
        {
            if (_prevGroup is null)
            {
                return;
            }

            EndsHypo = _prevGroup == 0;
            EndsInRange = _prevGroup == 1;
            if (_prevGroup == 1)
            {
                TrailingInRangeMinutes = _currentMinutes;
                ClosePreviousInRangeStreak();
            }
        }

        private void ClosePreviousInRangeStreak()
        {
            if (_prevGroup != 1)
            {
                return;
            }

            if (_inFirstStreak)
            {
                LeadingInRangeMinutes = _currentMinutes;
            }
            LongestInRangeStreak = Math.Max(LongestInRangeStreak, _currentMinutes);
        }
    }

    private readonly record struct IntervalStats(
        int MinutesLow,
        int MinutesInRange,
        int MinutesHigh,
        int MinutesVeryHigh,
        int HypoEventCount,
        int LongestInRangeStreakMinutes,
        bool StartsInRange,
        bool EndsInRange,
        int LeadingInRangeMinutes,
        int TrailingInRangeMinutes,
        bool StartsHypo,
        bool EndsHypo);

    private readonly record struct TreatmentStats(
        decimal TotalCalories,
        decimal TotalCarbs,
        decimal TotalProtein,
        decimal TotalFat,
        bool HasFoodTreatment,
        decimal TotalBasalUnits,
        decimal TotalBolusUnits,
        decimal IcrRatioSum,
        int IcrTreatmentCount);
}
