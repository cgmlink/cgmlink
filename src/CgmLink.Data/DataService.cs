using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CgmLink.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CgmLink.Data;

public partial class DataService : IHostedService, IDisposable
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DataService> _logger;
    private readonly DataServiceOptions _options;
    private Timer? _timer;

    private bool _disposed;

    public DataService(IServiceScopeFactory scopeFactory, ILogger<DataService> logger, IOptions<DataServiceOptions> options)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        if (disposing)
        {
            _timer?.Dispose();
        }

        _disposed = true;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        StartingDataService();

        _timer = new Timer(DoWork, cancellationToken, TimeSpan.Zero, _options.RunInterval);

        return Task.CompletedTask;
    }

    private async void DoWork(object? state)
    {
        try
        {
            if (state is not CancellationToken cancellationToken)
            {
                throw new ArgumentException("State must be a CancellationToken", nameof(state));
            }

            await DoWorkAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            DataServiceFailed(ex);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        StoppingDataService();
        _timer?.Change(Timeout.Infinite, 0);

        return Task.CompletedTask;
    }

    internal async Task DoWorkAsync(CancellationToken cancellationToken)
    {
        StartingDataClean();

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CgmLinkDbContext>();

        var utcNow = DateTimeOffset.UtcNow;
        var todayUtc = DateOnly.FromDateTime(utcNow.UtcDateTime);

        AggregatingData();
        await AggregateCompletedDaysAsync(db, todayUtc, utcNow, cancellationToken).ConfigureAwait(false);

        DeletingExpiredData();
        var rawCutoff = new DateTimeOffset(todayUtc.AddDays(-_options.DataAggregationAge).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        await PruneExpiredRawDataAsync(db, rawCutoff, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task AggregateCompletedDaysAsync(
        CgmLinkDbContext db,
        DateOnly todayUtc,
        DateTimeOffset aggregatedAt,
        CancellationToken cancellationToken)
    {
        var todayUtcStart = new DateTimeOffset(todayUtc.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        // Fetch lightweight activity summaries for all completed UTC days still in raw tables.
        var readingDays = await db.Readings
            .AsNoTracking()
            .Where(r => r.Created < todayUtcStart)
            .Select(r => new { r.UserId, r.Created })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var readingCountsByDay = readingDays
            .GroupBy(r => (r.UserId, DateOnly.FromDateTime(r.Created.UtcDateTime)))
            .ToDictionary(g => g.Key, g => g.Count());

        var treatmentActivity = await db.Treatments
            .AsNoTracking()
            .Where(t => t.Created < todayUtcStart)
            .Select(t => new { t.UserId, t.Created, t.Updated, t.Deleted })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var treatmentMaxActivityByDay = treatmentActivity
            .GroupBy(t => (t.UserId, DateOnly.FromDateTime(t.Created.UtcDateTime)))
            .ToDictionary(
                g => g.Key,
                g => g.Max(t =>
                {
                    var latest = t.Created;
                    if (t.Updated is not null && t.Updated.Value > latest)
                    {
                        latest = t.Updated.Value;
                    }
                    if (t.Deleted is not null && t.Deleted.Value > latest)
                    {
                        latest = t.Deleted.Value;
                    }
                    return latest;
                }));

        var candidateDays = new HashSet<(Guid UserId, DateOnly DateUtc)>(readingCountsByDay.Keys);
        candidateDays.UnionWith(treatmentMaxActivityByDay.Keys);

        if (candidateDays.Count == 0)
        {
            return;
        }

        var minDate = candidateDays.Min(c => c.DateUtc);
        var existingByKey = await db.DailyInsights
            .Where(d => d.DateUtc >= minDate && d.DateUtc < todayUtc)
            .ToDictionaryAsync(d => (d.UserId, d.DateUtc), cancellationToken)
            .ConfigureAwait(false);

        var dirtyDays = candidateDays
            .Where(key =>
            {
                if (!existingByKey.TryGetValue(key, out var existing))
                {
                    return true;
                }

                var rawReadingCount = readingCountsByDay.GetValueOrDefault(key, 0);
                if (rawReadingCount != existing.ReadingCount)
                {
                    return true;
                }

                return treatmentMaxActivityByDay.TryGetValue(key, out var latestActivity) &&
                       latestActivity > existing.AggregatedAt;
            })
            .OrderBy(k => k.UserId)
            .ThenBy(k => k.DateUtc)
            .ToList();

        if (dirtyDays.Count == 0)
        {
            return;
        }

        var dirtyUserIds = dirtyDays.Select(d => d.UserId).Distinct().ToList();
        var userThresholds = await db.Users
            .AsNoTracking()
            .Where(u => dirtyUserIds.Contains(u.Id))
            .Select(u => new
            {
                u.Id,
                Low = u.Settings != null ? u.Settings.LowSugarThreshold : DailyInsightCalculator.DefaultLowSugarThreshold,
                High = u.Settings != null ? u.Settings.HighSugarThreshold : DailyInsightCalculator.DefaultHighSugarThreshold,
            })
            .ToDictionaryAsync(u => u.Id, u => (u.Low, u.High), cancellationToken)
            .ConfigureAwait(false);

        foreach (var (userId, dateUtc) in dirtyDays)
        {
            var dayStart = new DateTimeOffset(dateUtc.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var dayEnd = dayStart.AddDays(1);

            var dayReadings = await db.Readings
                .AsNoTracking()
                .Where(r => r.UserId == userId && r.Created >= dayStart && r.Created < dayEnd)
                .OrderBy(r => r.Created)
                .Select(r => new DailyInsightCalculator.ReadingSample(r.Created, r.GlucoseLevel))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var dayTreatments = await db.Treatments
                .AsNoTracking()
                .Where(t => t.UserId == userId && t.Deleted == null && t.Created >= dayStart && t.Created < dayEnd)
                .Select(t => new DailyInsightCalculator.TreatmentSample(
                    t.Calories,
                    t.Carbs,
                    t.Protein,
                    t.Fat,
                    t.Meals.Any() || t.Ingredients.Any() || t.NutritionIngredients.Any(),
                    t.Injection != null && t.Injection.UserId == userId && t.Injection.Insulin != null &&
                        (t.Injection.Insulin.UserId == null || t.Injection.Insulin.UserId == userId)
                        ? t.Injection.Insulin.Type
                        : null,
                    t.Injection != null && t.Injection.UserId == userId && t.Injection.Insulin != null &&
                        (t.Injection.Insulin.UserId == null || t.Injection.Insulin.UserId == userId)
                        ? t.Injection.Units
                        : null))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var (low, high) = userThresholds.TryGetValue(userId, out var tThresholds)
                ? tThresholds
                : (DailyInsightCalculator.DefaultLowSugarThreshold, DailyInsightCalculator.DefaultHighSugarThreshold);

            var computed = DailyInsightCalculator.Compute(
                userId, dateUtc, aggregatedAt, dayReadings, dayTreatments, low, high);

            if (existingByKey.TryGetValue((userId, dateUtc), out var existing))
            {
                existing.AggregatedAt = computed.AggregatedAt;
                existing.ReadingCount = computed.ReadingCount;
                existing.SumGlucose = computed.SumGlucose;
                existing.M2 = computed.M2;
                existing.MinutesLow = computed.MinutesLow;
                existing.MinutesInRange = computed.MinutesInRange;
                existing.MinutesHigh = computed.MinutesHigh;
                existing.MinutesVeryHigh = computed.MinutesVeryHigh;
                existing.HypoEventCount = computed.HypoEventCount;
                existing.LongestInRangeStreakMinutes = computed.LongestInRangeStreakMinutes;
                existing.StartsInRange = computed.StartsInRange;
                existing.EndsInRange = computed.EndsInRange;
                existing.LeadingInRangeMinutes = computed.LeadingInRangeMinutes;
                existing.TrailingInRangeMinutes = computed.TrailingInRangeMinutes;
                existing.StartsHypo = computed.StartsHypo;
                existing.EndsHypo = computed.EndsHypo;
                existing.HourlyBucketsJson = computed.HourlyBucketsJson;
                existing.TotalCalories = computed.TotalCalories;
                existing.TotalCarbs = computed.TotalCarbs;
                existing.TotalProtein = computed.TotalProtein;
                existing.TotalFat = computed.TotalFat;
                existing.HasFoodTreatment = computed.HasFoodTreatment;
                existing.TotalBasalUnits = computed.TotalBasalUnits;
                existing.TotalBolusUnits = computed.TotalBolusUnits;
                existing.IcrRatioSum = computed.IcrRatioSum;
                existing.IcrTreatmentCount = computed.IcrTreatmentCount;
            }
            else
            {
                db.DailyInsights.Add(computed);
                existingByKey[(userId, dateUtc)] = computed;
            }
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static async Task PruneExpiredRawDataAsync(
        CgmLinkDbContext db,
        DateTimeOffset rawCutoff,
        CancellationToken cancellationToken)
    {
        // Delete treatments first (cascades to treatment_meals/ingredients/nutrition_ingredients),
        // then orphan injections, then readings not still referenced by a kept treatment.
        await db.Treatments
            .Where(t => t.Created < rawCutoff)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        await db.Injections
            .Where(i => i.Created < rawCutoff && !db.Treatments.Any(t => t.InjectionId == i.Id))
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        await db.Readings
            .Where(r => r.Created < rawCutoff && !db.Treatments.Any(t => t.ReadingId == r.Id))
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    [LoggerMessage(LogLevel.Information, "Starting data service.")]
    private partial void StartingDataService();

    [LoggerMessage(LogLevel.Information, "Aggregating data.")]
    private partial void AggregatingData();

    [LoggerMessage(LogLevel.Information, "Deleting expired data.")]
    private partial void DeletingExpiredData();

    [LoggerMessage(LogLevel.Error, "Data service failed.")]
    private partial void DataServiceFailed(Exception ex);

    [LoggerMessage(LogLevel.Information, "Starting data clean.")]
    private partial void StartingDataClean();

    [LoggerMessage(LogLevel.Information, "Stopping data service.")]
    private partial void StoppingDataService();
}
