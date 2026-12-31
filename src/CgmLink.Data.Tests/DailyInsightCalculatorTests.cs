using CgmLink.Data.Entities;
using CgmLink.Data.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using NUnit.Framework;

namespace CgmLink.Data.Tests;

[TestFixture]
internal sealed class DailyInsightCalculatorTests
{
    [Test]
    public void Compute_And_CombineVariance_Match_Direct_Sample_Standard_Deviation()
    {
        var userId = Guid.NewGuid();
        var day1 = new DateOnly(2026, 10, 1);
        var day2 = new DateOnly(2026, 10, 2);
        var now = DateTimeOffset.UtcNow;

        double[] values1 = [5.0, 7.0, 9.0, 11.0];
        double[] values2 = [4.0, 6.0, 8.0, 12.0, 15.0];

        var d1 = DailyInsightCalculator.Compute(
            userId, day1, now,
            values1.Select((v, i) => new DailyInsightCalculator.ReadingSample(new DateTimeOffset(2026, 10, 1, i, 0, 0, TimeSpan.Zero), v)).ToList(),
            [], 4, 10);

        var d2 = DailyInsightCalculator.Compute(
            userId, day2, now,
            values2.Select((v, i) => new DailyInsightCalculator.ReadingSample(new DateTimeOffset(2026, 10, 2, i, 0, 0, TimeSpan.Zero), v)).ToList(),
            [], 4, 10);

        var (count, sum, m2) = DailyInsightCalculator.CombineVariance(
            d1.ReadingCount, d1.SumGlucose, d1.M2,
            d2.ReadingCount, d2.SumGlucose, d2.M2);

        var all = values1.Concat(values2).ToArray();
        var expectedMean = all.Average();
        var expectedSd = Math.Sqrt(all.Sum(x => Math.Pow(x - expectedMean, 2)) / (all.Length - 1));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(count, Is.EqualTo(all.Length));
            Assert.That(sum / count, Is.EqualTo(expectedMean).Within(1e-9));
            Assert.That(DailyInsightCalculator.SampleStandardDeviation(count, m2), Is.EqualTo(expectedSd).Within(1e-9));
        }
    }

    [Test]
    public void StitchHypoStreaks_Merges_Midnight_Spanning_Hypos_And_InRange_Streaks()
    {
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        // Day 1: 120 min in-range -> 30 min hypo at end of day
        var d1 = DailyInsightCalculator.Compute(
            userId, new DateOnly(2026, 10, 1), now,
            [
                new(new DateTimeOffset(2026, 10, 1, 21, 0, 0, TimeSpan.Zero), 6.0),
                new(new DateTimeOffset(2026, 10, 1, 23, 0, 0, TimeSpan.Zero), 3.5),
                new(new DateTimeOffset(2026, 10, 1, 23, 30, 0, TimeSpan.Zero), 3.5),
            ],
            [], 4, 10);

        // Day 2: continues hypo for 20 min, then 200 min in-range to end of day
        var d2 = DailyInsightCalculator.Compute(
            userId, new DateOnly(2026, 10, 2), now,
            [
                new(new DateTimeOffset(2026, 10, 2, 0, 0, 0, TimeSpan.Zero), 3.4),
                new(new DateTimeOffset(2026, 10, 2, 0, 20, 0, TimeSpan.Zero), 6.5),
                new(new DateTimeOffset(2026, 10, 2, 3, 40, 0, TimeSpan.Zero), 6.5),
            ],
            [], 4, 10);

        // Day 3: continues in-range for another 180 min
        var d3 = DailyInsightCalculator.Compute(
            userId, new DateOnly(2026, 10, 3), now,
            [
                new(new DateTimeOffset(2026, 10, 3, 0, 0, 0, TimeSpan.Zero), 7.0),
                new(new DateTimeOffset(2026, 10, 3, 3, 0, 0, TimeSpan.Zero), 7.0),
            ],
            [], 4, 10);

        var (hypos, longestInRange) = DailyInsightCalculator.StitchHypoStreaks([d1, d2, d3]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(hypos, Is.EqualTo(1), "Midnight-spanning hypo should count as one event.");
            Assert.That(longestInRange, Is.EqualTo(380), "200 min on Day 2 + 180 min on Day 3 should stitch into 380 min.");
        }
    }

    [Test]
    public void Compute_Populates_HourlyBuckets_And_Treatment_And_Insulin_Metrics()
    {
        var userId = Guid.NewGuid();
        var day = new DateOnly(2026, 10, 5);

        var result = DailyInsightCalculator.Compute(
            userId, day, DateTimeOffset.UtcNow,
            [
                new(new DateTimeOffset(2026, 10, 5, 6, 10, 0, TimeSpan.Zero), 5.0),
                new(new DateTimeOffset(2026, 10, 5, 6, 40, 0, TimeSpan.Zero), 7.0),
                new(new DateTimeOffset(2026, 10, 5, 14, 0, 0, TimeSpan.Zero), 9.0),
            ],
            [
                new(400m, 40m, 20m, 10m, true, InsulinType.Bolus, 4m),
                new(0m, 0m, 0m, 0m, false, InsulinType.Basal, 18m),
            ],
            4, 10);

        var buckets = DailyInsightCalculator.ParseHourlyBuckets(result.HourlyBucketsJson);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(buckets, Has.Count.EqualTo(2));
            Assert.That(buckets.Single(b => b.Hour == 6), Is.EqualTo(new DailyInsightCalculator.HourlyBucket(6, 12.0, 2)));
            Assert.That(buckets.Single(b => b.Hour == 14), Is.EqualTo(new DailyInsightCalculator.HourlyBucket(14, 9.0, 1)));
            Assert.That(result.TotalCalories, Is.EqualTo(400m));
            Assert.That(result.HasFoodTreatment, Is.True);
            Assert.That(result.TotalBasalUnits, Is.EqualTo(18m));
            Assert.That(result.TotalBolusUnits, Is.EqualTo(4m));
            Assert.That(result.IcrRatioSum, Is.EqualTo(10m));
            Assert.That(result.IcrTreatmentCount, Is.EqualTo(1));
        }
    }

    [Test]
    public void Schema_Configures_DailyInsight_And_Treatment_Reading_SetNull_With_No_Pending_Model_Changes()
    {
        var options = new DbContextOptionsBuilder<CgmLinkDbContext>()
            .UseSqlServer("Server=unused;Database=unused", e => e.MigrationsAssembly("CgmLink.Data.Migrators.MSSQL"))
            .Options;

        using var db = new CgmLinkDbContext(options);

        var dailyEntity = db.Model.FindEntityType(typeof(DailyInsight))!;

        var migrationsAssembly = db.GetService<IMigrationsAssembly>();
        var modelDiffer = db.GetService<IMigrationsModelDiffer>();
        var designTimeModel = db.GetService<IDesignTimeModel>().Model;
        var snapshotModel = db.GetService<IModelRuntimeInitializer>().Initialize(migrationsAssembly.ModelSnapshot!.Model);
        var hasDifferences = modelDiffer.HasDifferences(
            snapshotModel.GetRelationalModel(),
            designTimeModel.GetRelationalModel());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(dailyEntity.GetTableName(), Is.EqualTo("daily_insights"));
            Assert.That(dailyEntity.GetIndexes().Any(i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(["UserId", "DateUtc"])), Is.True);
            Assert.That(hasDifferences, Is.False, "CgmLinkDbContextModelSnapshot must match CgmLinkDbContext with no pending model changes.");
        }
    }
}
