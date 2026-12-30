using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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

    public sealed record HourlyBucket(int H, double S, int C);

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

        var readingCount = 0;
        var mean = 0d;
        var m2 = 0d;
        var sumGlucose = 0d;
        var hourSums = new double[24];
        var hourCounts = new int[24];

        foreach (var r in ordered)
        {
            readingCount++;
            sumGlucose += r.GlucoseLevel;
            var delta = r.GlucoseLevel - mean;
            mean += delta / readingCount;
            var delta2 = r.GlucoseLevel - mean;
            m2 += delta * delta2;

            var hour = r.Created.UtcDateTime.Hour;
            hourSums[hour] += r.GlucoseLevel;
            hourCounts[hour]++;
        }

        var minutesLow = 0;
        var minutesInRange = 0;
        var minutesHigh = 0;
        var minutesVeryHigh = 0;

        var hypoEventCount = 0;
        var longestInRangeStreak = 0;
        var startsInRange = false;
        var endsInRange = false;
        var leadingInRangeMinutes = 0;
        var trailingInRangeMinutes = 0;
        var startsHypo = false;
        var endsHypo = false;

        int? prevStreakGroup = null;
        var currentStreakMinutes = 0;
        var inFirstStreak = true;

        for (var i = 0; i < ordered.Count - 1; i++)
        {
            var current = ordered[i];
            var next = ordered[i + 1];
            var duration = (int)(next.Created - current.Created).TotalMinutes;
            if (duration < 0)
            {
                duration = 0;
            }

            // Time-in-range classification (matches TimeInRange SQL)
            var g = current.GlucoseLevel;
            if (g >= 0 && g <= lowThreshold)
            {
                minutesLow += duration;
            }
            else if (g >= highThreshold && g <= highThreshold + HighGlucoseThresholdOffset)
            {
                minutesHigh += duration;
            }
            else if (g > highThreshold + HighGlucoseThresholdOffset)
            {
                minutesVeryHigh += duration;
            }
            else
            {
                minutesInRange += duration;
            }

            // Hypo / streak classification (matches HypoEvents SQL)
            var group = g < lowThreshold ? 0 : (g <= highThreshold ? 1 : 2);

            if (prevStreakGroup is null)
            {
                startsHypo = group == 0;
                startsInRange = group == 1;
                prevStreakGroup = group;
                currentStreakMinutes = duration;
                if (group == 0)
                {
                    hypoEventCount = 1;
                }
            }
            else if (group == prevStreakGroup)
            {
                currentStreakMinutes += duration;
            }
            else
            {
                if (prevStreakGroup == 1)
                {
                    if (inFirstStreak)
                    {
                        leadingInRangeMinutes = currentStreakMinutes;
                    }
                    if (currentStreakMinutes > longestInRangeStreak)
                    {
                        longestInRangeStreak = currentStreakMinutes;
                    }
                }

                inFirstStreak = false;
                prevStreakGroup = group;
                currentStreakMinutes = duration;
                if (group == 0)
                {
                    hypoEventCount++;
                }
            }
        }

        if (prevStreakGroup is not null)
        {
            endsHypo = prevStreakGroup == 0;
            endsInRange = prevStreakGroup == 1;
            if (prevStreakGroup == 1)
            {
                if (inFirstStreak)
                {
                    leadingInRangeMinutes = currentStreakMinutes;
                }
                trailingInRangeMinutes = currentStreakMinutes;
                if (currentStreakMinutes > longestInRangeStreak)
                {
                    longestInRangeStreak = currentStreakMinutes;
                }
            }
        }

        var hourlyBuckets = new List<HourlyBucket>();
        for (var h = 0; h < 24; h++)
        {
            if (hourCounts[h] > 0)
            {
                hourlyBuckets.Add(new HourlyBucket(h, hourSums[h], hourCounts[h]));
            }
        }

        var totalCalories = 0m;
        var totalCarbs = 0m;
        var totalProtein = 0m;
        var totalFat = 0m;
        var hasFoodTreatment = false;
        var totalBasalUnits = 0m;
        var totalBolusUnits = 0m;
        var icrRatioSum = 0m;
        var icrTreatmentCount = 0;

        foreach (var t in treatments)
        {
            totalCalories += t.Calories;
            totalCarbs += t.Carbs;
            totalProtein += t.Protein;
            totalFat += t.Fat;

            if (t.HasFood)
            {
                hasFoodTreatment = true;
            }

            if (t.InsulinUnits is > 0 && t.InsulinType is not null)
            {
                if (t.InsulinType == InsulinType.Basal)
                {
                    totalBasalUnits += t.InsulinUnits.Value;
                }
                else if (t.InsulinType == InsulinType.Bolus)
                {
                    totalBolusUnits += t.InsulinUnits.Value;
                    if (t.HasFood)
                    {
                        icrRatioSum += t.Carbs / t.InsulinUnits.Value;
                        icrTreatmentCount++;
                    }
                }
            }
            else if (t.InsulinUnits is not null && t.InsulinType is not null)
            {
                if (t.InsulinType == InsulinType.Basal)
                {
                    totalBasalUnits += t.InsulinUnits.Value;
                }
                else if (t.InsulinType == InsulinType.Bolus)
                {
                    totalBolusUnits += t.InsulinUnits.Value;
                }
            }
        }

        return new DailyInsight
        {
            UserId = userId,
            DateUtc = dateUtc,
            AggregatedAt = aggregatedAt,
            ReadingCount = readingCount,
            SumGlucose = sumGlucose,
            M2 = m2,
            MinutesLow = minutesLow,
            MinutesInRange = minutesInRange,
            MinutesHigh = minutesHigh,
            MinutesVeryHigh = minutesVeryHigh,
            HypoEventCount = hypoEventCount,
            LongestInRangeStreakMinutes = longestInRangeStreak,
            StartsInRange = startsInRange,
            EndsInRange = endsInRange,
            LeadingInRangeMinutes = leadingInRangeMinutes,
            TrailingInRangeMinutes = trailingInRangeMinutes,
            StartsHypo = startsHypo,
            EndsHypo = endsHypo,
            HourlyBucketsJson = hourlyBuckets.Count > 0 ? JsonSerializer.Serialize(hourlyBuckets) : null,
            TotalCalories = totalCalories,
            TotalCarbs = totalCarbs,
            TotalProtein = totalProtein,
            TotalFat = totalFat,
            HasFoodTreatment = hasFoodTreatment,
            TotalBasalUnits = totalBasalUnits,
            TotalBolusUnits = totalBolusUnits,
            IcrRatioSum = icrRatioSum,
            IcrTreatmentCount = icrTreatmentCount,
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

            if (day.LongestInRangeStreakMinutes > longestInRange)
            {
                longestInRange = day.LongestInRangeStreakMinutes;
            }

            var entireDayInRange = day.StartsInRange && day.EndsInRange &&
                                   day.LeadingInRangeMinutes == day.LongestInRangeStreakMinutes &&
                                   day.TrailingInRangeMinutes == day.LongestInRangeStreakMinutes &&
                                   day.MinutesLow == 0 && day.MinutesHigh == 0 && day.MinutesVeryHigh == 0;

            if (isConsecutive && prevEndsInRange && day.StartsInRange)
            {
                var bridged = carryInRangeMinutes + day.LeadingInRangeMinutes;
                if (bridged > longestInRange)
                {
                    longestInRange = bridged;
                }

                carryInRangeMinutes = entireDayInRange ? bridged : (day.EndsInRange ? day.TrailingInRangeMinutes : 0);
            }
            else
            {
                carryInRangeMinutes = day.EndsInRange ? day.TrailingInRangeMinutes : 0;
            }

            prevDate = day.DateUtc;
            prevEndsInRange = day.EndsInRange;
            prevEndsHypo = day.EndsHypo;
        }

        return (totalHypos, longestInRange);
    }
}
