using CgmLink.Nutrition.Caching;
using CgmLink.Nutrition.Caching.Ef;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using CachedProduct = CgmLink.Nutrition.Caching.Entities.NutritionProduct;
using CachedServing = CgmLink.Nutrition.Caching.Entities.NutritionServing;

namespace CgmLink.Nutrition.Tests;

[TestFixture]
internal sealed class NutritionCacheComplianceTests
{
    private static readonly string[] ExpectedRemainingProducts = ["keep-1"];
    private static readonly string[] ExpectedRemainingServings = ["s-keep"];

    [Test]
    public async Task SqlCacheCleanupService_Deletes_Expired_Products_And_Cascades_Servings()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var dbOptions = new DbContextOptionsBuilder<NutritionCacheDbContext>()
            .UseSqlite(connection)
            .Options;

        var services = new ServiceCollection();
        services.AddScoped<NutritionCacheDbContext>(_ => new SqliteNutritionCacheDbContext(dbOptions));
        await using var provider = services.BuildServiceProvider();

        using (var initScope = provider.CreateScope())
        {
            var initDb = initScope.ServiceProvider.GetRequiredService<NutritionCacheDbContext>();
            await initDb.Database.EnsureCreatedAsync();
            initDb.NutritionProducts.AddRange(
                new CachedProduct
                {
                    Source = "fatsecret",
                    ProductId = "expired-1",
                    Name = "Expired",
                    ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1),
                    Servings = [new CachedServing { Source = "fatsecret", ProductId = "expired-1", ServingId = "s-exp" }],
                },
                new CachedProduct
                {
                    Source = "fatsecret",
                    ProductId = "keep-1",
                    Name = "Unexpired",
                    ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
                    Servings = [new CachedServing { Source = "fatsecret", ProductId = "keep-1", ServingId = "s-keep" }],
                });
            await initDb.SaveChangesAsync();
        }

        using var cleanup = new SqlCacheCleanupService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<SqlCacheCleanupService>.Instance,
            Options.Create(new NutritionOptions { CacheCleanupInterval = TimeSpan.FromHours(1) }));

        await cleanup.DoWorkAsync(CancellationToken.None);

        using var verifyScope = provider.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<NutritionCacheDbContext>();
        var remainingProducts = await verifyDb.NutritionProducts.Select(p => p.ProductId).ToListAsync();
        var remainingServings = await verifyDb.NutritionServings.Select(s => s.ServingId).ToListAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(remainingProducts, Is.EqualTo(ExpectedRemainingProducts));
            Assert.That(remainingServings, Is.EqualTo(ExpectedRemainingServings));
        }
    }

    [TestCase(1)]
    [TestCase(10)]
    public async Task SqlCacheCleanupService_StartAsync_And_StopAsync_Succeed_For_Short_And_Long_Intervals(int intervalMinutes)
    {
        await using var provider = new ServiceCollection().BuildServiceProvider();
        using var cleanup = new SqlCacheCleanupService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<SqlCacheCleanupService>.Instance,
            Options.Create(new NutritionOptions { CacheCleanupInterval = TimeSpan.FromMinutes(intervalMinutes) }));

        await Assert.DoesNotThrowAsync(async () =>
        {
            await cleanup.StartAsync(CancellationToken.None);
            await cleanup.StopAsync(CancellationToken.None);
        });
    }

    [Test]
    public void Cache_Schema_Stores_Only_Expected_Fields_And_Cascades_Serving_Deletes()
    {
        var dbOptions = new DbContextOptionsBuilder<NutritionCacheDbContext>()
            .UseSqlServer("Server=unused;Database=unused")
            .Options;
        using var db = new NutritionCacheDbContext(dbOptions);

        var productEntity = db.Model.FindEntityType(typeof(CachedProduct))!;
        var servingEntity = db.Model.FindEntityType(typeof(CachedServing))!;
        var servingFk = servingEntity.GetForeignKeys().Single();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(productEntity.GetProperties().Select(p => p.Name), Is.EquivalentTo(new[]
            {
                nameof(CachedProduct.Source),
                nameof(CachedProduct.ProductId),
                nameof(CachedProduct.Name),
                nameof(CachedProduct.Barcode),
                nameof(CachedProduct.ExpiresAt),
                nameof(CachedProduct.CachedAt),
            }));
            Assert.That(servingEntity.GetProperties().Select(p => p.Name), Is.EquivalentTo(new[]
            {
                nameof(CachedServing.Source),
                nameof(CachedServing.ProductId),
                nameof(CachedServing.ServingId),
                nameof(CachedServing.Description),
                nameof(CachedServing.ServingAmount),
                nameof(CachedServing.ServingUnit),
                nameof(CachedServing.Calories),
                nameof(CachedServing.Carbs),
                nameof(CachedServing.Protein),
                nameof(CachedServing.Fat),
            }));
            Assert.That(servingFk.DeleteBehavior, Is.EqualTo(DeleteBehavior.Cascade));
        }
    }

    // SQLite cannot translate DateTimeOffset comparisons in ExecuteDeleteAsync without a numeric converter.
    private sealed class SqliteNutritionCacheDbContext(DbContextOptions<NutritionCacheDbContext> options)
        : NutritionCacheDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<CachedProduct>()
                .Property(p => p.ExpiresAt)
                .HasConversion(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));
        }
    }
}
