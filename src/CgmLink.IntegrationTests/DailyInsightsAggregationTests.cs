using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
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
using CgmLink.Identity.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Testcontainers.MsSql;

namespace CgmLink.IntegrationTests;

[TestFixture]
internal sealed class DailyInsightsAggregationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private MsSqlContainer _sqlContainer = null!;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private Guid _userId;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _sqlContainer = new MsSqlBuilder()
            .WithImage("mcr.microsoft.com/mssql/server:2025-latest")
            .Build();
        await _sqlContainer.StartAsync();

        var primaryConnectionString = new SqlConnectionStringBuilder(_sqlContainer.GetConnectionString())
        {
            InitialCatalog = "CgmLinkDailyInsightsTest",
        }.ConnectionString;

        var cacheConnectionString = new SqlConnectionStringBuilder(_sqlContainer.GetConnectionString())
        {
            InitialCatalog = "CgmLinkDailyInsightsCache",
        }.ConnectionString;

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Data:DbProvider", "mssql");
            builder.UseSetting("Data:ConnectionString", primaryConnectionString);
            builder.UseSetting("DataService:RunInterval", "24:00:00");
            builder.UseSetting("DataService:DataAggregationAge", "30");
            builder.UseSetting("DataService:DataExpireAge", "90");
            builder.UseSetting("Nutrition:CacheProvider", "ef");
            builder.UseSetting("Nutrition:CacheConnectionString", cacheConnectionString);
            builder.UseSetting("FatSecret:ClientId", "test-client-id");
            builder.UseSetting("FatSecret:ClientSecret", Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
            builder.UseSetting("Identity:TokenSigningKey", Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
            builder.UseSetting("Identity:TokenExpirationInMinutes", "60");
            builder.UseSetting("Identity:Issuer", "cgmlink-test");
            builder.UseSetting("Identity:Audience", "cgmlink-test");
            builder.UseSetting("Identity:RefreshTokenCookiePath", "/");
            builder.UseSetting("Swagger:Enabled", "false");
        });

        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
        });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CgmLinkDbContext>();
        var tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();

        _userId = Guid.NewGuid();
        var user = new Patient
        {
            Id = _userId,
            Email = "daily-insights-test@example.com",
            PasswordHash = "unused",
            AcceptedTerms = true,
            IsVerified = true,
            Settings = new UserSettings
            {
                UserId = _userId,
                LowSugarThreshold = 4.0,
                HighSugarThreshold = 10.0,
            },
        };
        db.Patients.Add(user);
        await db.SaveChangesAsync();

        var jwt = tokenService.GenerateJwtToken(user);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }
        if (_sqlContainer is not null)
        {
            await _sqlContainer.DisposeAsync();
        }
    }

    [Test]
    public async Task Ninety_Days_Of_Data_Aggregates_Prunes_And_Serves_All_Insights_Accurately()
    {
        var todayUtcStart = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero);
        var from90d = todayUtcStart.AddDays(-90);
        var toNow = todayUtcStart.AddHours(1); // includes partial current UTC day

        // 1. Seed 90 completed UTC days (288 readings/day = 25,920 readings, 360 treatments, 360 injections)
        //    plus a partial current day and a boundary treatment at day -30 00:05 linked to day -31 23:55.
        Guid boundaryTreatmentId;
        await using (var seedScope = _factory.Services.CreateAsyncScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<CgmLinkDbContext>();
            db.ChangeTracker.AutoDetectChangesEnabled = false;

            var bolus = new Insulin { UserId = _userId, Name = "NovaRapid", Type = InsulinType.Bolus };
            var basal = new Insulin { UserId = _userId, Name = "Tresiba", Type = InsulinType.Basal };
            var meal = new Meal
            {
                UserId = _userId,
                Name = "Standard Meal",
                Created = from90d,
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
                var dayStart = todayUtcStart.AddDays(dayOffset);
                var dayIndex = dayOffset + 90; // 0..89

                // 288 readings per day (every 5 minutes) with deterministic pattern across all 4 glucose bands:
                // - Days 10..12 stay strictly in-range (multi-day streak test)
                // - Day 20 ends in hypo and Day 21 starts in hypo (midnight-spanning hypo test)
                // - Other days cycle across low, in-range, high, and very-high by hour of day
                for (var step = 0; step < 288; step++)
                {
                    var created = dayStart.AddMinutes(step * 5);
                    var hour = step / 12;
                    double glucose;

                    if (dayIndex is >= 10 and <= 12)
                    {
                        glucose = 6.2 + (hour % 3) * 0.4; // strictly in-range (4..10)
                    }
                    else if (dayIndex == 20 && hour >= 23)
                    {
                        glucose = 3.4; // midnight-spanning hypo start
                    }
                    else if (dayIndex == 21 && hour == 0 && step < 6)
                    {
                        glucose = 3.5; // midnight-spanning hypo continuation
                    }
                    else
                    {
                        glucose = hour switch
                        {
                            3 when dayIndex % 3 == 0 => 3.6, // periodic overnight hypo
                            8 or 13 or 19 => 11.2 + (dayIndex % 3) * 0.5, // post-meal high (10..13)
                            20 when dayIndex % 5 == 0 => 14.2, // occasional very high (>13)
                            _ => 5.5 + (hour % 6) * 0.5 + (dayIndex % 4) * 0.2, // in-range
                        };
                    }

                    var reading = new Reading
                    {
                        UserId = _userId,
                        Created = created,
                        GlucoseLevel = glucose,
                        Direction = ReadingDirection.Steady,
                    };
                    readings.Add(reading);

                    if (dayOffset == -31 && step == 287)
                    {
                        dayMinus31LastReading = reading;
                    }
                }

                // 3 meal+bolus treatments per day (skip food on every 10th day to test AverageNutrition denominator)
                if (dayIndex % 10 != 0)
                {
                    int[] mealHours = [7, 12, 18];
                    foreach (var mealHour in mealHours)
                    {
                        var tTime = dayStart.AddHours(mealHour);
                        var units = 4m + (mealHour == 18 ? 2m : 0m);
                        var carbs = units * 10m; // exact 10 g/U ICR
                        var inj = new Injection
                        {
                            UserId = _userId,
                            InsulinId = bolus.Id,
                            Units = units,
                            Created = tTime,
                        };
                        injections.Add(inj);

                        var treatment = new Treatment
                        {
                            UserId = _userId,
                            Created = tTime,
                            InjectionId = inj.Id,
                            ReadingId = readings[^1].Id, // links treatments to readings to exercise FK behavior
                            Calories = carbs * 10m,
                            Carbs = carbs,
                            Protein = 25m,
                            Fat = 15m,
                            Meals = [new TreatmentMeal { MealId = meal.Id, Quantity = 1, Created = tTime }],
                        };
                        treatments.Add(treatment);
                    }
                }

                // 1 basal injection treatment per day
                var basalTime = dayStart.AddHours(22);
                var basalInj = new Injection
                {
                    UserId = _userId,
                    InsulinId = basal.Id,
                    Units = 18m,
                    Created = basalTime,
                };
                injections.Add(basalInj);
                treatments.Add(new Treatment
                {
                    UserId = _userId,
                    Created = basalTime,
                    InjectionId = basalInj.Id,
                    Calories = 0m,
                    Carbs = 0m,
                    Protein = 0m,
                    Fat = 0m,
                });
            }

            // Partial current UTC day (todayUtcStart..todayUtcStart+1h): 12 readings + 1 breakfast treatment
            for (var step = 0; step < 12; step++)
            {
                readings.Add(new Reading
                {
                    UserId = _userId,
                    Created = todayUtcStart.AddMinutes(step * 5),
                    GlucoseLevel = 6.5 + step * 0.1,
                    Direction = ReadingDirection.Steady,
                });
            }

            var todayBolus = new Injection
            {
                UserId = _userId,
                InsulinId = bolus.Id,
                Units = 5m,
                Created = todayUtcStart.AddMinutes(30),
            };
            injections.Add(todayBolus);
            treatments.Add(new Treatment
            {
                UserId = _userId,
                Created = todayUtcStart.AddMinutes(30),
                InjectionId = todayBolus.Id,
                Calories = 400m,
                Carbs = 50m,
                Protein = 20m,
                Fat = 10m,
                Meals = [new TreatmentMeal { MealId = meal.Id, Quantity = 1, Created = todayUtcStart.AddMinutes(30) }],
            });

            // Boundary treatment on day -30 at 00:05 referencing day -31 23:55 reading (which will be pruned!)
            var boundaryTreatment = new Treatment
            {
                UserId = _userId,
                Created = todayUtcStart.AddDays(-30).AddMinutes(5),
                ReadingId = dayMinus31LastReading!.Id,
                Calories = 0m,
                Carbs = 0m,
                Protein = 0m,
                Fat = 0m,
            };
            boundaryTreatmentId = boundaryTreatment.Id;
            treatments.Add(boundaryTreatment);

            db.Readings.AddRange(readings);
            db.Injections.AddRange(injections);
            db.Treatments.AddRange(treatments);
            await db.SaveChangesAsync();
        }

        // 2. Capture all 9 insights BEFORE aggregation (pure raw SQL Server baseline)
        var before = await FetchAllInsightsAsync(from90d, toNow);

        // 3. Run DataService aggregation + pruning against real SQL Server
        var dataService = _factory.Services.GetServices<IHostedService>().OfType<DataService>().Single();
        await dataService.DoWorkAsync(CancellationToken.None);

        // 4. Verify database state after aggregation & pruning
        await using (var verifyScope = _factory.Services.CreateAsyncScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<CgmLinkDbContext>();
            var cutoff = todayUtcStart.AddDays(-30);

            var aggregateCount = await db.DailyInsights.CountAsync(d => d.UserId == _userId);
            var todayAggregateExists = await db.DailyInsights.AnyAsync(d => d.UserId == _userId && d.DateUtc == DateOnly.FromDateTime(todayUtcStart.UtcDateTime));
            var expiredReadings = await db.Readings.CountAsync(r => r.UserId == _userId && r.Created < cutoff);
            var remainingReadings = await db.Readings.CountAsync(r => r.UserId == _userId);
            var expiredTreatments = await db.Treatments.CountAsync(t => t.UserId == _userId && t.Created < cutoff);
            var expiredInjections = await db.Injections.CountAsync(i => i.UserId == _userId && i.Created < cutoff);
            var boundaryTreatment = await db.Treatments.SingleAsync(t => t.Id == boundaryTreatmentId);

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

        // Verify device-sync/graphing endpoint returns 0 readings for pruned historical window (-80d..-40d)
        var prunedGraphResponse = await _client.GetAsync(
            $"/api/v1/readings?from={Uri.EscapeDataString(todayUtcStart.AddDays(-80).ToString("O"))}&to={Uri.EscapeDataString(todayUtcStart.AddDays(-40).ToString("O"))}&minuteInterval=15");
        Assert.That(prunedGraphResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using (var prunedGraphJson = JsonDocument.Parse(await prunedGraphResponse.Content.ReadAsStringAsync()))
        {
            Assert.That(prunedGraphJson.RootElement.GetArrayLength(), Is.Zero, "Pruned readings must not appear in graphing endpoint.");
        }

        // 5. Re-query all 9 insights over the exact same 90-day range AFTER aggregation & pruning
        var after = await FetchAllInsightsAsync(from90d, toNow);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(after.AverageGlucose, Is.EqualTo(before.AverageGlucose).Within(1e-6));
            Assert.That(after.Variability.StandardDeviation, Is.EqualTo(before.Variability.StandardDeviation).Within(1e-4));
            Assert.That(after.Variability.CoefficientOfVariation, Is.EqualTo(before.Variability.CoefficientOfVariation).Within(1e-4));

            Assert.That(after.HourlyAverage, Has.Count.EqualTo(24));
            for (var h = 0; h < 24; h++)
            {
                Assert.That(after.HourlyAverage[h].ReadingCount, Is.EqualTo(before.HourlyAverage[h].ReadingCount), $"Hour {h} count mismatch");
                Assert.That(after.HourlyAverage[h].AverageGlucoseLevel, Is.EqualTo(before.HourlyAverage[h].AverageGlucoseLevel).Within(1e-6), $"Hour {h} avg mismatch");
            }

            Assert.That(after.TimeInRange.Ranges, Has.Count.EqualTo(4));
            for (var i = 0; i < 4; i++)
            {
                var afterRange = after.TimeInRange.Ranges.Single(r => r.RangeId == i);
                var beforeRange = before.TimeInRange.Ranges.Single(r => r.RangeId == i);
                Assert.That(afterRange.Percentage, Is.EqualTo(beforeRange.Percentage).Within(0.5m), $"TIR range {i} % mismatch");
            }

            Assert.That(after.HypoEvents.HypoEventCount, Is.EqualTo(before.HypoEvents.HypoEventCount));
            Assert.That(after.HypoEvents.LongestStreakInRangeMinutes, Is.EqualTo(before.HypoEvents.LongestStreakInRangeMinutes).Within(20));

            Assert.That(after.TotalNutrition, Is.EqualTo(before.TotalNutrition));
            Assert.That(after.AverageNutrition, Is.EqualTo(before.AverageNutrition));
            Assert.That(after.Insulin, Is.EqualTo(before.Insulin));
            Assert.That(after.Icr, Is.EqualTo(before.Icr).Within(0.0001m));
        }

        // 6. Query a purely pruned historical window (-85d..-40d, zero raw rows in DB) and confirm all 9 insights work
        var historicalOnly = await FetchAllInsightsAsync(todayUtcStart.AddDays(-85), todayUtcStart.AddDays(-40));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(historicalOnly.AverageGlucose, Is.GreaterThan(0));
            Assert.That(historicalOnly.Variability.StandardDeviation, Is.GreaterThan(0));
            Assert.That(historicalOnly.HourlyAverage.Sum(h => h.ReadingCount), Is.EqualTo(45 * 288));
            Assert.That(historicalOnly.TimeInRange.Ranges.Sum(r => r.TotalMinutes), Is.GreaterThan(0));
            Assert.That(historicalOnly.HypoEvents.HypoEventCount, Is.GreaterThan(0));
            Assert.That(historicalOnly.HypoEvents.LongestStreakInRangeMinutes, Is.GreaterThan(2 * 1400)); // 3-day in-range streak (days 10..12)
            Assert.That(historicalOnly.TotalNutrition.TotalCalories, Is.GreaterThan(0));
            Assert.That(historicalOnly.AverageNutrition.Calories, Is.GreaterThan(0));
            Assert.That(historicalOnly.Insulin.TotalBasalUnits, Is.EqualTo(45 * 18m));
            Assert.That(historicalOnly.Insulin.TotalBolusUnits, Is.GreaterThan(0));
            Assert.That(historicalOnly.Icr, Is.EqualTo(10m).Within(0.0001m));
        }
    }

    private async Task<InsightsSnapshot> FetchAllInsightsAsync(DateTimeOffset from, DateTimeOffset to)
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

    private async Task<T> GetJsonAsync<T>(string uri)
    {
        var response = await _client.GetAsync(uri);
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
