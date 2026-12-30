using CgmLink.Data.Entities;
using CgmLink.Data.Enums;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;

namespace CgmLink.Data.Tests;

[TestFixture]
public class DataServiceTests
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<CgmLinkDbContext> _dbOptions = null!;
    private DataService _sut = null!;
    private Mock<IServiceScopeFactory> _scopeFactory = null!;
    private Mock<IOptions<DataServiceOptions>> _options = null!;
    private Mock<ILogger<DataService>> _logger = null!;

    private sealed class SqliteCgmLinkDbContext(DbContextOptions<CgmLinkDbContext> options) : CgmLinkDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            // SQLite cannot translate DateTimeOffset comparisons without a numeric converter.
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    if (property.ClrType == typeof(DateTimeOffset))
                    {
                        property.SetValueConverter(new DateTimeOffsetToBinaryConverter());
                    }
                    else if (property.ClrType == typeof(DateTimeOffset?))
                    {
                        property.SetValueConverter(new DateTimeOffsetToBinaryConverter());
                    }
                }
            }
        }
    }

    [SetUp]
    public void SetUp()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _dbOptions = new DbContextOptionsBuilder<CgmLinkDbContext>()
            .UseSqlite(_connection)
            .Options;

        using (var initDb = new SqliteCgmLinkDbContext(_dbOptions))
        {
            initDb.Database.EnsureCreated();
        }

        _scopeFactory = new Mock<IServiceScopeFactory>();
        _scopeFactory.Setup(x => x.CreateScope())
            .Returns(() =>
            {
                var db = new SqliteCgmLinkDbContext(_dbOptions);
                var scope = new Mock<IServiceScope>();
                var serviceProvider = new Mock<IServiceProvider>();
                serviceProvider.Setup(x => x.GetService(typeof(CgmLinkDbContext))).Returns(db);
                scope.Setup(x => x.ServiceProvider).Returns(serviceProvider.Object);
                scope.Setup(x => x.Dispose()).Callback(db.Dispose);
                return scope.Object;
            });

        _options = new Mock<IOptions<DataServiceOptions>>();
        _options.Setup(o => o.Value).Returns(new DataServiceOptions { DataAggregationAge = 30, RunInterval = TimeSpan.FromHours(1) });
        _logger = new Mock<ILogger<DataService>>();
        _logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);

        _sut = new DataService(_scopeFactory.Object, _logger.Object, _options.Object);
    }

    [TearDown]
    public void TearDown()
    {
        _sut.Dispose();
        _connection.Dispose();
    }

    [Test]
    public void Constructor()
    {
        Assert.Throws<ArgumentNullException>(() => new DataService(null!, _logger.Object, _options.Object));
        Assert.Throws<ArgumentNullException>(() => new DataService(_scopeFactory.Object, null!, _options.Object));
        Assert.Throws<ArgumentNullException>(() => new DataService(_scopeFactory.Object, _logger.Object, null!));
    }

    [Test]
    public async Task StartAsync_Starts_Timer_And_Logs()
    {
        await _sut.StartAsync(CancellationToken.None);
        _logger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString() == "Starting data service."),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Test]
    public async Task StopAsync_Stops_Timer_And_Logs()
    {
        await _sut.StopAsync(CancellationToken.None);
        _logger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString() == "Stopping data service."),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Test]
    public void StartAsync_Logs_Error_When_Cancellation_Token_Is_Not_Cancellation_Token()
    {
        var invalidState = new object();

        Assert.DoesNotThrow(() => _sut.GetType()
            .GetMethod("DoWork", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            ?.Invoke(_sut, [invalidState]));

        _logger.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString() == "Data service failed."),
                It.IsAny<ArgumentException>(),
                It.Is<Func<It.IsAnyType, Exception?, string>>((_, _) => true)),
            Times.Once);
    }

    [Test]
    public async Task DoWorkAsync_Logs_Starting_Aggregating_And_Deleting()
    {
        await _sut.DoWorkAsync(CancellationToken.None).ConfigureAwait(false);
        _logger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString() == "Starting data clean."),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
        _logger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString() == "Aggregating data."),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
        _logger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString() == "Deleting expired data."),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Test]
    public async Task DoWorkAsync_Aggregates_Completed_Days_And_Prunes_Old_Treatments_Injections_And_Readings()
    {
        var userId = Guid.NewGuid();
        var todayUtcStart = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero);
        var oldDay = todayUtcStart.AddDays(-35);
        var recentDay = todayUtcStart.AddDays(-2);
        var boundaryOldReadingTime = todayUtcStart.AddDays(-30).AddMinutes(-5);
        var boundaryNewTreatmentTime = todayUtcStart.AddDays(-30).AddMinutes(5);

        Guid boundaryTreatmentId;

        await using (var seedDb = new SqliteCgmLinkDbContext(_dbOptions))
        {
            var user = new Patient
            {
                Id = userId,
                Email = "agg@test.local",
                PasswordHash = "hash",
                Settings = new UserSettings { UserId = userId, LowSugarThreshold = 4, HighSugarThreshold = 10 }
            };
            var bolus = new Insulin { UserId = userId, Name = "NovaRapid", Type = InsulinType.Bolus };
            var meal = new Meal { UserId = userId, Name = "Oats", Created = oldDay, Calories = 300m, Carbs = 50m, Protein = 10m, Fat = 5m };

            var oldReading1 = new Reading { UserId = userId, Created = oldDay.AddHours(8), GlucoseLevel = 6.0, Direction = ReadingDirection.Steady };
            var oldReading2 = new Reading { UserId = userId, Created = oldDay.AddHours(9), GlucoseLevel = 8.0, Direction = ReadingDirection.Steady };
            var oldInjection = new Injection { UserId = userId, InsulinId = bolus.Id, Units = 5m, Created = oldDay.AddHours(8) };
            var oldTreatment = new Treatment
            {
                UserId = userId,
                Created = oldDay.AddHours(8),
                ReadingId = oldReading1.Id,
                InjectionId = oldInjection.Id,
                Calories = 300m,
                Carbs = 50m,
                Protein = 10m,
                Fat = 5m,
                Meals = [new TreatmentMeal { MealId = meal.Id, Quantity = 1, Created = oldDay.AddHours(8) }]
            };

            // A newer treatment referencing an expired reading right across the 30-day cutoff.
            var boundaryOldReading = new Reading { UserId = userId, Created = boundaryOldReadingTime, GlucoseLevel = 7.0, Direction = ReadingDirection.Steady };
            var boundaryNewTreatment = new Treatment
            {
                UserId = userId,
                Created = boundaryNewTreatmentTime,
                ReadingId = boundaryOldReading.Id,
                Calories = 100m,
                Carbs = 15m,
                Protein = 3m,
                Fat = 2m,
            };
            boundaryTreatmentId = boundaryNewTreatment.Id;

            var recentReading = new Reading { UserId = userId, Created = recentDay.AddHours(10), GlucoseLevel = 5.5, Direction = ReadingDirection.Steady };
            var todayReading = new Reading { UserId = userId, Created = todayUtcStart.AddMinutes(10), GlucoseLevel = 6.5, Direction = ReadingDirection.Steady };

            seedDb.Users.Add(user);
            seedDb.Insulins.Add(bolus);
            seedDb.Meals.Add(meal);
            seedDb.Readings.AddRange(oldReading1, oldReading2, boundaryOldReading, recentReading, todayReading);
            seedDb.Injections.Add(oldInjection);
            seedDb.Treatments.AddRange(oldTreatment, boundaryNewTreatment);
            await seedDb.SaveChangesAsync();
        }

        await _sut.DoWorkAsync(CancellationToken.None);

        await using var verifyDb = new SqliteCgmLinkDbContext(_dbOptions);
        var oldDateUtc = DateOnly.FromDateTime(oldDay.UtcDateTime);
        var oldAggregate = await verifyDb.DailyInsights.SingleOrDefaultAsync(d => d.UserId == userId && d.DateUtc == oldDateUtc);
        var recentAggregate = await verifyDb.DailyInsights.SingleOrDefaultAsync(d => d.UserId == userId && d.DateUtc == DateOnly.FromDateTime(recentDay.UtcDateTime));
        var todayAggregate = await verifyDb.DailyInsights.SingleOrDefaultAsync(d => d.UserId == userId && d.DateUtc == DateOnly.FromDateTime(todayUtcStart.UtcDateTime));
        var boundaryTreatment = await verifyDb.Treatments.SingleAsync(t => t.Id == boundaryTreatmentId);

        Assert.Multiple(() =>
        {
            Assert.That(oldAggregate, Is.Not.Null);
            Assert.That(oldAggregate!.ReadingCount, Is.EqualTo(2));
            Assert.That(oldAggregate.SumGlucose, Is.EqualTo(14.0));
            Assert.That(oldAggregate.TotalCalories, Is.EqualTo(300m));
            Assert.That(oldAggregate.TotalCarbs, Is.EqualTo(50m));
            Assert.That(oldAggregate.HasFoodTreatment, Is.True);
            Assert.That(oldAggregate.TotalBolusUnits, Is.EqualTo(5m));
            Assert.That(oldAggregate.IcrRatioSum, Is.EqualTo(10m));
            Assert.That(oldAggregate.IcrTreatmentCount, Is.EqualTo(1));

            Assert.That(recentAggregate, Is.Not.Null);
            Assert.That(recentAggregate!.ReadingCount, Is.EqualTo(1));
            Assert.That(todayAggregate, Is.Null, "Incomplete current UTC day must not be aggregated yet.");

            // Expired unreferenced raw rows (> 30d) were pruned; recent, today, and the boundary-referenced reading remain.
            Assert.That(verifyDb.Readings.Count(), Is.EqualTo(3));
            Assert.That(verifyDb.Injections.Count(), Is.EqualTo(0));
            Assert.That(verifyDb.Treatments.Count(), Is.EqualTo(1));
            Assert.That(boundaryTreatment.ReadingId, Is.Not.Null, "Boundary treatment must keep its ReadingId until the treatment itself expires.");
        });
    }

    [Test]
    public async Task DoWorkAsync_Reaggregates_Day_When_Recent_Treatment_Is_Updated()
    {
        var userId = Guid.NewGuid();
        var yesterday = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-1), TimeSpan.Zero);
        Guid treatmentId;

        await using (var seedDb = new SqliteCgmLinkDbContext(_dbOptions))
        {
            seedDb.Users.Add(new Patient { Id = userId, Email = "edit@test.local", PasswordHash = "hash" });
            var treatment = new Treatment
            {
                UserId = userId,
                Created = yesterday.AddHours(12),
                Calories = 200m,
                Carbs = 20m,
                Protein = 5m,
                Fat = 2m,
            };
            treatmentId = treatment.Id;
            seedDb.Treatments.Add(treatment);
            await seedDb.SaveChangesAsync();
        }

        await _sut.DoWorkAsync(CancellationToken.None);

        await using (var editDb = new SqliteCgmLinkDbContext(_dbOptions))
        {
            var treatment = await editDb.Treatments.SingleAsync(t => t.Id == treatmentId);
            treatment.Calories = 450m;
            treatment.Updated = DateTimeOffset.UtcNow.AddSeconds(1);
            await editDb.SaveChangesAsync();
        }

        await _sut.DoWorkAsync(CancellationToken.None);

        await using var verifyDb = new SqliteCgmLinkDbContext(_dbOptions);
        var aggregate = await verifyDb.DailyInsights.SingleAsync(d => d.UserId == userId && d.DateUtc == DateOnly.FromDateTime(yesterday.UtcDateTime));
        Assert.That(aggregate.TotalCalories, Is.EqualTo(450m));
    }
}
