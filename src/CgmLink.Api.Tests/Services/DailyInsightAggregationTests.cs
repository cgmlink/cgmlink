using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CgmLink.Api.Endpoints.Insights.AverageGlucose;
using CgmLink.Api.Endpoints.Insights.GlucoseVariability;
using CgmLink.Api.Endpoints.Insights.HourlyAverageGlucose;
using CgmLink.Api.Endpoints.Insights.HypoEvents;
using CgmLink.Api.Endpoints.Insights.MealGlucose;
using CgmLink.Api.Endpoints.Insights.TimeInRange;
using CgmLink.Api.Models;
using CgmLink.Api.Services;
using CgmLink.Data;
using CgmLink.Data.Entities;
using CgmLink.Data.Enums;
using CgmLink.Data.Repository;
using CgmLink.Data.Tests;
using CgmLink.Identity.Authentication;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;

namespace CgmLink.Api.Tests.Services;

[TestFixture]
public sealed class DailyInsightAggregationTests
{
    [Test]
    public void Partition_Splits_Partial_Start_And_End_Around_Aggregated_Days()
    {
        var from = new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero);
        var to = new DateTimeOffset(2026, 10, 4, 15, 0, 0, TimeSpan.Zero);

        var bounds = DailyInsightRange.GetFullUtcDayBounds(from, to, todayUtcOverride: new DateOnly(2026, 10, 10));
        Assert.That(bounds, Is.EqualTo((new DateOnly(2026, 10, 2), new DateOnly(2026, 10, 3))));

        var aggregates = new List<DailyInsight>
        {
            new() { DateUtc = new DateOnly(2026, 10, 2), AggregatedAt = to },
            new() { DateUtc = new DateOnly(2026, 10, 3), AggregatedAt = to },
        };

        var windows = DailyInsightRange.GetUncoveredWindows(from, to, aggregates);

        Assert.That(windows, Has.Count.EqualTo(2));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(windows[0].From, Is.EqualTo(from));
            Assert.That(windows[0].To, Is.EqualTo(new DateTimeOffset(2026, 10, 2, 0, 0, 0, TimeSpan.Zero).AddTicks(-1)));
            Assert.That(windows[1].From, Is.EqualTo(new DateTimeOffset(2026, 10, 4, 0, 0, 0, TimeSpan.Zero)));
            Assert.That(windows[1].To, Is.EqualTo(to));
        }
    }

    [Test]
    public async Task InsightsService_Combines_DailyInsights_And_Raw_Edge_Treatments()
    {
        var userId = Guid.NewGuid();
        var from = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        var to = new DateTimeOffset(2026, 10, 3, 12, 0, 0, TimeSpan.Zero);

        var dailyInsights = new Mock<IRepository<DailyInsight>>();
        dailyInsights.Setup(r => r.GetAll(It.IsAny<FindOptions>())).Returns(new TestAsyncEnumerable<DailyInsight>([
            new DailyInsight
            {
                UserId = userId,
                DateUtc = new DateOnly(2026, 10, 1),
                AggregatedAt = to,
                TotalCalories = 1000m,
                TotalCarbs = 100m,
                TotalProtein = 50m,
                TotalFat = 20m,
                HasFoodTreatment = true,
                TotalBasalUnits = 16m,
                TotalBolusUnits = 10m,
                IcrRatioSum = 20m,
                IcrTreatmentCount = 2,
            },
            new DailyInsight
            {
                UserId = userId,
                DateUtc = new DateOnly(2026, 10, 2),
                AggregatedAt = to,
                TotalCalories = 0m,
                HasFoodTreatment = false,
                TotalBasalUnits = 16m,
            },
        ]));

        var bolus = new Insulin { UserId = userId, Name = "Bolus", Type = CgmLink.Data.Enums.InsulinType.Bolus };
        var rawTreatment = new Treatment
        {
            UserId = userId,
            Created = new DateTimeOffset(2026, 10, 3, 8, 0, 0, TimeSpan.Zero),
            Calories = 500m,
            Carbs = 50m,
            Protein = 25m,
            Fat = 10m,
            Meals = [new TreatmentMeal { Quantity = 1, Created = to }],
            Injection = new Injection { UserId = userId, InsulinId = bolus.Id, Insulin = bolus, Units = 5m, Created = to },
        };
        var treatments = new Mock<IRepository<Treatment>>();
        treatments.Setup(r => r.GetAll(It.IsAny<FindOptions>())).Returns(new TestAsyncEnumerable<Treatment>([rawTreatment]));

        var service = new InsightsService(treatments.Object, Mock.Of<IRepository<Reading>>(), dailyInsights.Object, Options.Create(new MealGlucoseSettings()));

        var totalNutrition = await service.GetTotalNutritionAsync(userId, from, to);
        var avgNutrition = await service.GetAverageNutritionAsync(userId, from, to);
        var insulin = await service.GetInsulinInsightsAsync(userId, from, to);
        var icr = await service.GetInsulinToCarbRatioAsync(userId, from, to);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(totalNutrition.TotalCalories, Is.EqualTo(1500m));
            Assert.That(avgNutrition.Calories, Is.EqualTo(750m)); // 2 food days: Oct 1 (1000) + Oct 3 (500)
            Assert.That(insulin.TotalBasalUnits, Is.EqualTo(32m));
            Assert.That(insulin.TotalBolusUnits, Is.EqualTo(15m));
            Assert.That(icr, Is.EqualTo(10m)); // (20 + 50/5) / 3 = 10
        }
    }

    [Test]
    public async Task AverageGlucose_And_HourlyAverageGlucose_Combine_DailyInsights_With_Raw_Edge()
    {
        var userId = Guid.NewGuid();
        var from = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        var to = new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero);

        var day1 = DailyInsightCalculator.Compute(
            userId, new DateOnly(2026, 10, 1), to,
            [
                new(new DateTimeOffset(2026, 10, 1, 6, 0, 0, TimeSpan.Zero), 100),
                new(new DateTimeOffset(2026, 10, 1, 6, 30, 0, TimeSpan.Zero), 120),
            ],
            [], 4, 10);

        var currentUser = new Mock<ICurrentUser>();
        currentUser.Setup(u => u.GetUserId()).Returns(userId);
        var dailyRepo = new Mock<IRepository<DailyInsight>>();
        dailyRepo.Setup(r => r.GetAll(It.IsAny<FindOptions>())).Returns(new[] { day1 }.AsQueryable());

        var rawReading = new Reading
        {
            UserId = userId,
            Created = new DateTimeOffset(2026, 10, 2, 6, 0, 0, TimeSpan.Zero),
            GlucoseLevel = 140,
            Direction = CgmLink.Data.Enums.ReadingDirection.Steady,
        };
        var readingRepo = new Mock<IRepository<Reading>>();
        readingRepo.Setup(r => r.GetAll(It.IsAny<FindOptions>())).Returns(new[] { rawReading }.AsQueryable());
        readingRepo.Setup(r => r.FromSqlRaw<CgmLink.Api.Endpoints.Insights.HourlyAverageGlucose.Endpoint.HourlyAverage>(
                It.IsAny<string>(), It.IsAny<FindOptions>(), It.IsAny<object[]>()))
            .Returns(new[] { new CgmLink.Api.Endpoints.Insights.HourlyAverageGlucose.Endpoint.HourlyAverage { Hour = 6, AverageGlucoseLevel = 140, ReadingCount = 1 } }.AsQueryable());

        var avgValidator = new Mock<IValidator<AverageGlucoseRequest>>();
        avgValidator.Setup(v => v.ValidateAsync(It.IsAny<AverageGlucoseRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ValidationResult());

        var avgResult = await CgmLink.Api.Endpoints.Insights.AverageGlucose.Endpoint.HandleAsync(
            new AverageGlucoseRequest { From = from, To = to },
            avgValidator.Object, currentUser.Object, readingRepo.Object, dailyRepo.Object);

        var hourlyValidator = new Mock<IValidator<HourlyAverageGlucoseRequest>>();
        hourlyValidator.Setup(v => v.ValidateAsync(It.IsAny<HourlyAverageGlucoseRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ValidationResult());

        var hourlyResult = await CgmLink.Api.Endpoints.Insights.HourlyAverageGlucose.Endpoint.HandleAsync(
            new HourlyAverageGlucoseRequest { From = from, To = to },
            hourlyValidator.Object, currentUser.Object, readingRepo.Object, dailyRepo.Object, CancellationToken.None);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(((Ok<double>)avgResult.Result).Value, Is.EqualTo(120));
            var sixAm = ((Ok<List<HourlyAverageGlucoseResponse>>)hourlyResult.Result).Value!.Single(h => h.Hour == 6);
            Assert.That(sixAm.ReadingCount, Is.EqualTo(3));
            Assert.That(sixAm.AverageGlucoseLevel, Is.EqualTo(120));
        }
    }

    [Test]
    public async Task TimeInRange_Combines_DailyInsights_When_Fully_Covered()
    {
        var userId = Guid.NewGuid();
        var from = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        var to = new DateTimeOffset(2026, 10, 2, 0, 0, 0, TimeSpan.Zero);

        var dailyRepo = new Mock<IRepository<DailyInsight>>();
        dailyRepo.Setup(r => r.GetAll(It.IsAny<FindOptions>())).Returns(new[]
        {
            new DailyInsight
            {
                UserId = userId,
                DateUtc = new DateOnly(2026, 10, 1),
                AggregatedAt = to,
                MinutesLow = 20,
                MinutesInRange = 140,
                MinutesHigh = 30,
                MinutesVeryHigh = 10,
            }
        }.AsQueryable());

        var rangeRepo = new Mock<IRepository<GlucoseRange>>();
        rangeRepo.Setup(r => r.FromSqlRaw<GlucoseRange>(It.IsAny<string>(), It.IsAny<FindOptions>(), It.IsAny<object[]>()))
            .Returns(new[]
            {
                new GlucoseRange { RangeId = 0, TotalMinutes = 0, Percentage = 0m, RangeMin = 0, RangeMax = 4 },
                new GlucoseRange { RangeId = 1, TotalMinutes = 0, Percentage = 0m, RangeMin = 4, RangeMax = 10 },
                new GlucoseRange { RangeId = 2, TotalMinutes = 0, Percentage = 0m, RangeMin = 10, RangeMax = 13 },
                new GlucoseRange { RangeId = 3, TotalMinutes = 0, Percentage = 0m, RangeMin = 13, RangeMax = double.MaxValue },
            }.AsQueryable());

        var currentUser = new Mock<ICurrentUser>();
        currentUser.Setup(u => u.GetUserId()).Returns(userId);
        var validator = new Mock<IValidator<TimeInRangeRequest>>();
        validator.Setup(v => v.ValidateAsync(It.IsAny<TimeInRangeRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ValidationResult());

        var result = await CgmLink.Api.Endpoints.Insights.TimeInRange.Endpoint.HandleAsync(
            new TimeInRangeRequest { From = from, To = to },
            validator.Object, currentUser.Object, rangeRepo.Object, dailyRepo.Object, CancellationToken.None);

        var ranges = ((Ok<TimeInRangeResponse>)result.Result).Value!.Ranges;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ranges.Single(r => r.RangeId == 0).TotalMinutes, Is.EqualTo(20));
            Assert.That(ranges.Single(r => r.RangeId == 1).TotalMinutes, Is.EqualTo(140));
            Assert.That(ranges.Single(r => r.RangeId == 1).Percentage, Is.EqualTo(70m));
            Assert.That(ranges.Single(r => r.RangeId == 2).TotalMinutes, Is.EqualTo(30));
            Assert.That(ranges.Single(r => r.RangeId == 3).TotalMinutes, Is.EqualTo(10));
        }
    }
}
