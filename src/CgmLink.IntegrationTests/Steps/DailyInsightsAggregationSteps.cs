using System.Net;
using System.Text.Json;
using CgmLink.Api.Endpoints.Insights.AverageNutrition;
using CgmLink.Api.Endpoints.Insights.GlucoseVariability;
using CgmLink.Api.Endpoints.Insights.HourlyAverageGlucose;
using CgmLink.Api.Endpoints.Insights.HypoEvents;
using CgmLink.Api.Endpoints.Insights.Insulin;
using CgmLink.Api.Endpoints.Insights.TimeInRange;
using CgmLink.Api.Endpoints.Insights.TotalNutrition;
using CgmLink.Data;
using CgmLink.Data.Entities;
using CgmLink.Data.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Reqnroll;

namespace CgmLink.IntegrationTests.Steps;

[Binding]
internal sealed class DailyInsightsAggregationSteps
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private DateTimeOffset _todayUtcStart;
    private DateTimeOffset _from90d;
    private DateTimeOffset _toNow;
    private Guid _boundaryTreatmentId;
    private InsightsSnapshot _before = null!;

    [Given(@"90 days of readings, treatments, and injections exist for the user")]
    public async Task Given90DaysOfDataExist()
    {
        var userId = IntegrationTestHost.TestUserId;
        _todayUtcStart = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero);
        _from90d = _todayUtcStart.AddDays(-90);
        _toNow = _todayUtcStart.AddHours(1);

        await using var seedScope = IntegrationTestHost.Factory.Services.CreateAsyncScope();
        var db = seedScope.ServiceProvider.GetRequiredService<CgmLinkDbContext>();
        db.ChangeTracker.AutoDetectChangesEnabled = false;

        var bolus = new Insulin { UserId = userId, Name = "NovaRapid", Type = InsulinType.Bolus };
        var basal = new Insulin { UserId = userId, Name = "Tresiba", Type = InsulinType.Basal };
        var meal = new Meal
        {
            UserId = userId,
            Name = "Standard Meal",
            Created = _from90d,
            Calories = 500m,
            Carbs = 50m,
            Protein = 25m,
            Fat = 15m,
        };
        db.Insulins.AddRange(bolus, basal);
        db.Meals.Add(meal);
        await db.SaveChangesAsync();

        var readings = new List<Reading>(90 * 288 + 12);
        var injections = new List<Injection>(90 * 4 + 1);
        var treatments = new List<Treatment>(90 * 4 + 2);
        Reading? dayMinus31LastReading = null;

        for (var dayOffset = -90; dayOffset < 0; dayOffset++)
        {
            var dayStart = _todayUtcStart.AddDays(dayOffset);
            var dayIndex = dayOffset + 90;

            for (var step = 0; step < 288; step++)
            {
                var created = dayStart.AddMinutes(step * 5);
                var reading = new Reading
                {
                    UserId = userId,
                    Created = created,
                    GlucoseLevel = ComputeSeedGlucose(dayIndex, step),
                    Direction = ReadingDirection.Steady,
                };
                readings.Add(reading);

                if (dayOffset == -31 && step == 287)
                {
                    dayMinus31LastReading = reading;
                }
            }

            if (dayIndex % 10 != 0)
            {
                AddMealTreatments(userId, dayStart, bolus.Id, meal.Id, readings[^1].Id, injections, treatments);
            }

            AddBasalTreatment(userId, dayStart.AddHours(22), basal.Id, injections, treatments);
        }

        AddPartialTodayData(userId, _todayUtcStart, bolus.Id, meal.Id, readings, injections, treatments);

        var boundaryTreatment = new Treatment
        {
            UserId = userId,
            Created = _todayUtcStart.AddDays(-30).AddMinutes(5),
            ReadingId = dayMinus31LastReading!.Id,
            Calories = 0m,
            Carbs = 0m,
            Protein = 0m,
            Fat = 0m,
        };
        _boundaryTreatmentId = boundaryTreatment.Id;
        treatments.Add(boundaryTreatment);

        db.Readings.AddRange(readings);
        db.Injections.AddRange(injections);
        db.Treatments.AddRange(treatments);
        await db.SaveChangesAsync();
    }

    [When(@"I record the 90-day insights baseline before aggregation")]
    public async Task WhenIRecordTheBaseline()
    {
        _before = await FetchAllInsightsAsync(_from90d, _toNow);
    }

    [When(@"the data aggregation and pruning service runs")]
    public static async Task WhenDataServiceRuns()
    {
        var dataService = IntegrationTestHost.Factory.Services.GetServices<IHostedService>().OfType<DataService>().Single();
        await dataService.DoWorkAsync(CancellationToken.None);
    }

    [Then(@"90 daily insight summaries exist and raw records older than 30 days are pruned")]
    public async Task ThenDailySummariesExistAndRawRecordsArePruned()
    {
        var userId = IntegrationTestHost.TestUserId;
        var cutoff = _todayUtcStart.AddDays(-30);

        await using var verifyScope = IntegrationTestHost.Factory.Services.CreateAsyncScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<CgmLinkDbContext>();

        var aggregateCount = await db.DailyInsights.CountAsync(d => d.UserId == userId);
        var todayAggregateExists = await db.DailyInsights.AnyAsync(
            d => d.UserId == userId && d.DateUtc == DateOnly.FromDateTime(_todayUtcStart.UtcDateTime));
        var expiredReadings = await db.Readings.CountAsync(r => r.UserId == userId && r.Created < cutoff);
        var remainingReadings = await db.Readings.CountAsync(r => r.UserId == userId);
        var expiredTreatments = await db.Treatments.CountAsync(t => t.UserId == userId && t.Created < cutoff);
        var expiredInjections = await db.Injections.CountAsync(i => i.UserId == userId && i.Created < cutoff);
        var boundaryTreatment = await db.Treatments.SingleAsync(t => t.Id == _boundaryTreatmentId);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(aggregateCount, Is.EqualTo(90), "All 90 completed UTC days must be aggregated.");
            Assert.That(todayAggregateExists, Is.False, "Incomplete current UTC day must not be aggregated.");
            Assert.That(expiredReadings, Is.EqualTo(1), "Only the single boundary reading referenced by a kept treatment should remain before cutoff.");
            Assert.That(remainingReadings, Is.EqualTo(30 * 288 + 12 + 1), "Last 30 days + today + 1 boundary-referenced reading must remain.");
            Assert.That(expiredTreatments, Is.Zero, "Treatments older than 30 days must be pruned.");
            Assert.That(expiredInjections, Is.Zero, "Injections older than 30 days must be pruned.");
            Assert.That(boundaryTreatment.ReadingId, Is.Not.Null, "Kept boundary treatment must retain its ReadingId until it expires.");
        }
    }

    [Then(@"pruned readings are not returned by the graphing endpoint")]
    public async Task ThenPrunedReadingsAreNotReturnedByGraphing()
    {
        var response = await IntegrationTestHost.Client.GetAsync(
            $"/api/v1/readings?from={Uri.EscapeDataString(_todayUtcStart.AddDays(-80).ToString("O"))}&to={Uri.EscapeDataString(_todayUtcStart.AddDays(-40).ToString("O"))}&minuteInterval=15");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.GetArrayLength(), Is.Zero, "Pruned readings must not appear in graphing endpoint.");
    }

    [Then(@"the 90-day insights match the pre-aggregation baseline")]
    public async Task ThenInsightsMatchBaseline()
    {
        var after = await FetchAllInsightsAsync(_from90d, _toNow);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(after.AverageGlucose, Is.EqualTo(_before.AverageGlucose).Within(1e-6));
            Assert.That(after.Variability.StandardDeviation, Is.EqualTo(_before.Variability.StandardDeviation).Within(1e-4));
            Assert.That(after.Variability.CoefficientOfVariation, Is.EqualTo(_before.Variability.CoefficientOfVariation).Within(1e-4));

            Assert.That(after.HourlyAverage, Has.Count.EqualTo(24));
            for (var h = 0; h < 24; h++)
            {
                Assert.That(after.HourlyAverage[h].ReadingCount, Is.EqualTo(_before.HourlyAverage[h].ReadingCount), $"Hour {h} count mismatch");
                Assert.That(after.HourlyAverage[h].AverageGlucoseLevel, Is.EqualTo(_before.HourlyAverage[h].AverageGlucoseLevel).Within(1e-6), $"Hour {h} avg mismatch");
            }

            Assert.That(after.TimeInRange.Ranges, Has.Count.EqualTo(4));
            for (var i = 0; i < 4; i++)
            {
                var afterRange = after.TimeInRange.Ranges.Single(r => r.RangeId == i);
                var beforeRange = _before.TimeInRange.Ranges.Single(r => r.RangeId == i);
                Assert.That(afterRange.Percentage, Is.EqualTo(beforeRange.Percentage).Within(0.5m), $"TIR range {i} % mismatch");
            }

            Assert.That(after.HypoEvents.HypoEventCount, Is.EqualTo(_before.HypoEvents.HypoEventCount));
            Assert.That(after.HypoEvents.LongestStreakInRangeMinutes, Is.EqualTo(_before.HypoEvents.LongestStreakInRangeMinutes).Within(20));

            Assert.That(after.TotalNutrition, Is.EqualTo(_before.TotalNutrition));
            Assert.That(after.AverageNutrition, Is.EqualTo(_before.AverageNutrition));
            Assert.That(after.Insulin, Is.EqualTo(_before.Insulin));
            Assert.That(after.Icr, Is.EqualTo(_before.Icr).Within(0.0001m));
        }
    }

    [Then(@"insights for a purely pruned historical window are still served accurately")]
    public async Task ThenPurelyPrunedHistoricalInsightsWork()
    {
        var historical = await FetchAllInsightsAsync(_todayUtcStart.AddDays(-85), _todayUtcStart.AddDays(-40));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(historical.AverageGlucose, Is.GreaterThan(0));
            Assert.That(historical.Variability.StandardDeviation, Is.GreaterThan(0));
            Assert.That(historical.HourlyAverage.Sum(h => h.ReadingCount), Is.EqualTo(45 * 288));
            Assert.That(historical.TimeInRange.Ranges.Sum(r => r.TotalMinutes), Is.GreaterThan(0));
            Assert.That(historical.HypoEvents.HypoEventCount, Is.GreaterThan(0));
            Assert.That(historical.HypoEvents.LongestStreakInRangeMinutes, Is.GreaterThan(2 * 1400));
            Assert.That(historical.TotalNutrition.TotalCalories, Is.GreaterThan(0));
            Assert.That(historical.AverageNutrition.Calories, Is.GreaterThan(0));
            Assert.That(historical.Insulin.TotalBasalUnits, Is.EqualTo(45 * 18m));
            Assert.That(historical.Insulin.TotalBolusUnits, Is.GreaterThan(0));
            Assert.That(historical.Icr, Is.EqualTo(10m).Within(0.0001m));
        }
    }

    private static double ComputeSeedGlucose(int dayIndex, int step)
    {
        var hour = step / 12;
        if (dayIndex is >= 10 and <= 12)
        {
            return 6.2 + (hour % 3) * 0.4;
        }
        if (dayIndex == 20 && hour >= 23)
        {
            return 3.4;
        }
        if (dayIndex == 21 && hour == 0 && step < 6)
        {
            return 3.5;
        }

        return hour switch
        {
            3 when dayIndex % 3 == 0 => 3.6,
            8 or 13 or 19 => 11.2 + (dayIndex % 3) * 0.5,
            20 when dayIndex % 5 == 0 => 14.2,
            _ => 5.5 + (hour % 6) * 0.5 + (dayIndex % 4) * 0.2,
        };
    }

    private static void AddMealTreatments(
        Guid userId, DateTimeOffset dayStart, Guid bolusId, Guid mealId, Guid readingId,
        List<Injection> injections, List<Treatment> treatments)
    {
        int[] mealHours = [7, 12, 18];
        foreach (var mealHour in mealHours)
        {
            var tTime = dayStart.AddHours(mealHour);
            var units = 4m + (mealHour == 18 ? 2m : 0m);
            var carbs = units * 10m;
            var inj = new Injection { UserId = userId, InsulinId = bolusId, Units = units, Created = tTime };
            injections.Add(inj);
            treatments.Add(new Treatment
            {
                UserId = userId,
                Created = tTime,
                InjectionId = inj.Id,
                ReadingId = readingId,
                Calories = carbs * 10m,
                Carbs = carbs,
                Protein = 25m,
                Fat = 15m,
                Meals = [new TreatmentMeal { MealId = mealId, Quantity = 1, Created = tTime }],
            });
        }
    }

    private static void AddBasalTreatment(
        Guid userId, DateTimeOffset basalTime, Guid basalId, List<Injection> injections, List<Treatment> treatments)
    {
        var basalInj = new Injection { UserId = userId, InsulinId = basalId, Units = 18m, Created = basalTime };
        injections.Add(basalInj);
        treatments.Add(new Treatment
        {
            UserId = userId,
            Created = basalTime,
            InjectionId = basalInj.Id,
            Calories = 0m,
            Carbs = 0m,
            Protein = 0m,
            Fat = 0m,
        });
    }

    private static void AddPartialTodayData(
        Guid userId, DateTimeOffset todayUtcStart, Guid bolusId, Guid mealId,
        List<Reading> readings, List<Injection> injections, List<Treatment> treatments)
    {
        for (var step = 0; step < 12; step++)
        {
            readings.Add(new Reading
            {
                UserId = userId,
                Created = todayUtcStart.AddMinutes(step * 5),
                GlucoseLevel = 6.5 + step * 0.1,
                Direction = ReadingDirection.Steady,
            });
        }

        var todayBolus = new Injection { UserId = userId, InsulinId = bolusId, Units = 5m, Created = todayUtcStart.AddMinutes(30) };
        injections.Add(todayBolus);
        treatments.Add(new Treatment
        {
            UserId = userId,
            Created = todayUtcStart.AddMinutes(30),
            InjectionId = todayBolus.Id,
            Calories = 400m,
            Carbs = 50m,
            Protein = 20m,
            Fat = 10m,
            Meals = [new TreatmentMeal { MealId = mealId, Quantity = 1, Created = todayUtcStart.AddMinutes(30) }],
        });
    }

    private static async Task<InsightsSnapshot> FetchAllInsightsAsync(DateTimeOffset from, DateTimeOffset to)
    {
        var qs = $"from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}";

        var avgGlucose = await GetJsonAsync<double>($"/api/v1/insights/average-glucose?{qs}");
        var variability = await GetJsonAsync<GlucoseVariabilityResponse>($"/api/v1/insights/glucose-variability?{qs}");
        var hourly = await GetJsonAsync<List<HourlyAverageGlucoseResponse>>($"/api/v1/insights/hourly-average-glucose?{qs}");
        var tir = await GetJsonAsync<TimeInRangeResponse>($"/api/v1/insights/time-in-range?{qs}");
        var hypos = await GetJsonAsync<HypoEventsResponse>($"/api/v1/insights/hypo-events?{qs}");
        var totalNutrition = await GetJsonAsync<TotalNutritionResponse>($"/api/v1/insights/total-nutrition?{qs}");
        var avgNutrition = await GetJsonAsync<AverageNutritionResponse>($"/api/v1/insights/average-nutrition?{qs}");
        var insulin = await GetJsonAsync<InsulinInsightsResponse>($"/api/v1/insights/insulin?{qs}");
        var icr = await GetJsonAsync<decimal?>($"/api/v1/insights/insulin-to-carb-ratio?{qs}");

        return new InsightsSnapshot(avgGlucose, variability, hourly, tir, hypos, totalNutrition, avgNutrition, insulin, icr);
    }

    private static async Task<T> GetJsonAsync<T>(string uri)
    {
        var response = await IntegrationTestHost.Client.GetAsync(uri);
        var body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), $"{uri} failed: {body}");
        return JsonSerializer.Deserialize<T>(body, JsonOptions)!;
    }

    private sealed record InsightsSnapshot(
        double AverageGlucose,
        GlucoseVariabilityResponse Variability,
        List<HourlyAverageGlucoseResponse> HourlyAverage,
        TimeInRangeResponse TimeInRange,
        HypoEventsResponse HypoEvents,
        TotalNutritionResponse TotalNutrition,
        AverageNutritionResponse AverageNutrition,
        InsulinInsightsResponse Insulin,
        decimal? Icr);
}
