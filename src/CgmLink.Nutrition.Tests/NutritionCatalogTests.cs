using CgmLink.Nutrition.Caching;
using CgmLink.Nutrition.Source;
using Microsoft.Extensions.Options;
using Moq;
using CachedProduct = CgmLink.Nutrition.Caching.Entities.NutritionProduct;

namespace CgmLink.Nutrition.Tests;

[TestFixture]
internal sealed class NutritionCatalogTests
{
    private Mock<INutritionSourceClient> _source = null!;
    private Mock<INutritionCache> _cache = null!;
    private NutritionCatalog _catalog = null!;

    [SetUp]
    public void SetUp()
    {
        _source = new Mock<INutritionSourceClient>();
        _source.SetupGet(source => source.Source).Returns("test");
        _source.SetupGet(source => source.Attribution).Returns("Current provider attribution");
        _cache = new Mock<INutritionCache>();
        _catalog = new NutritionCatalog(
            _source.Object,
            _cache.Object,
            Options.Create(new NutritionOptions { CacheExpiry = TimeSpan.FromHours(48) }));
    }

    [Test]
    public async Task GetAsync_Returns_Unexpired_Cached_Product_With_All_Servings()
    {
        var timestamp = DateTimeOffset.UtcNow.AddHours(-1);
        var cached = CachedProduct(expiresAt: DateTimeOffset.UtcNow.AddMinutes(1));
        cached.CachedAt = timestamp;
        _cache.Setup(cache => cache.GetAsync("test", "1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(cached);

        var product = await _catalog.GetAsync("1");

        Assert.That(product!.Servings.Select(serving => serving.ExternalId), Is.EqualTo(new[] { "a", "b" }));
        Assert.That(product.CachedAt, Is.EqualTo(timestamp));
        Assert.That(product.Attribution, Is.EqualTo("Current provider attribution"));
        _source.Verify(source => source.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task GetAsync_Refreshes_Expired_Cached_Product_And_Caps_Expiry_With_Cleanup_Interval_At_24_Hours()
    {
        _cache.Setup(cache => cache.GetAsync("test", "1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(CachedProduct(expiresAt: DateTimeOffset.UtcNow.AddMinutes(-1)));
        _source.Setup(source => source.GetAsync("1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(SourceProduct("fresh"));
        CachedProduct stored = null!;
        _cache.Setup(cache => cache.SetAsync(It.IsAny<CachedProduct>(), It.IsAny<CancellationToken>()))
            .Callback<CachedProduct, CancellationToken>((product, _) => stored = product);

        var before = DateTimeOffset.UtcNow;
        var product = await _catalog.GetAsync("1");

        Assert.Multiple(() =>
        {
            Assert.That(product!.Name, Is.EqualTo("fresh"));
            // Default CacheCleanupInterval is 1h, so CacheExpiry is capped at 23h (23h + 1h <= 24h).
            Assert.That(stored!.ExpiresAt, Is.InRange(before.AddHours(23), DateTimeOffset.UtcNow.AddHours(23)));
            Assert.That(product.CachedAt, Is.InRange(before, DateTimeOffset.UtcNow));
            Assert.That(stored.CachedAt, Is.EqualTo(product.CachedAt));
        });
    }

    [Test]
    public async Task GetByBarcodeAsync_Refreshes_Expired_Cached_Product_And_Caps_Expiry_With_Cleanup_Interval()
    {
        _cache.Setup(cache => cache.GetByBarcodeAsync("test", "123", It.IsAny<CancellationToken>()))
            .ReturnsAsync(CachedProduct(expiresAt: DateTimeOffset.UtcNow.AddMinutes(-1)));
        _source.Setup(source => source.GetByBarcodeAsync("123", It.IsAny<CancellationToken>()))
            .ReturnsAsync(SourceProduct("fresh"));
        CachedProduct stored = null!;
        _cache.Setup(cache => cache.SetAsync(It.IsAny<CachedProduct>(), It.IsAny<CancellationToken>()))
            .Callback<CachedProduct, CancellationToken>((product, _) => stored = product);

        var before = DateTimeOffset.UtcNow;
        var product = await _catalog.GetByBarcodeAsync("123");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(product!.Name, Is.EqualTo("fresh"));
            Assert.That(stored!.ExpiresAt, Is.InRange(before.AddHours(23), DateTimeOffset.UtcNow.AddHours(23)));
        }
    }

    [Test]
    public async Task SearchAsync_Does_Not_Cache_Results()
    {
        _source.Setup(source => source.SearchAsync("oats", 0, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync([SourceProduct("Oats")]);

        var results = await _catalog.SearchAsync("oats");

        Assert.That(results, Has.Count.EqualTo(1));
        _cache.Verify(cache => cache.SetAsync(It.IsAny<CachedProduct>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestCase(2, 1, 2)]
    [TestCase(48, 0, 24)]
    [TestCase(1, 24, 0)]
    public async Task GetAsync_Applies_CacheExpiry_And_CleanupInterval_Bounds(
        int expiryHours, int cleanupHours, int expectedLifetimeHours)
    {
        var catalog = new NutritionCatalog(
            _source.Object,
            _cache.Object,
            Options.Create(new NutritionOptions
            {
                CacheExpiry = TimeSpan.FromHours(expiryHours),
                CacheCleanupInterval = TimeSpan.FromHours(cleanupHours),
            }));
        _source.Setup(source => source.GetAsync("1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(SourceProduct("fresh"));
        CachedProduct stored = null!;
        _cache.Setup(cache => cache.SetAsync(It.IsAny<CachedProduct>(), It.IsAny<CancellationToken>()))
            .Callback<CachedProduct, CancellationToken>((product, _) => stored = product);

        var before = DateTimeOffset.UtcNow;
        await catalog.GetAsync("1");

        Assert.That(stored.ExpiresAt,
            Is.InRange(before.AddHours(expectedLifetimeHours), DateTimeOffset.UtcNow.AddHours(expectedLifetimeHours)));
    }

    [Test]
    public async Task GetByBarcodeAsync_Uses_Cache_Before_Provider()
    {
        _cache.Setup(cache => cache.GetByBarcodeAsync("test", "123", It.IsAny<CancellationToken>()))
            .ReturnsAsync(CachedProduct(expiresAt: DateTimeOffset.UtcNow.AddMinutes(1)));

        var product = await _catalog.GetByBarcodeAsync("123");

        Assert.That(product!.Barcode, Is.EqualTo("123"));
        _source.Verify(source => source.GetByBarcodeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static CachedProduct CachedProduct(DateTimeOffset expiresAt) => new()
    {
        Source = "test",
        ProductId = "1",
        Name = "cached",
        Barcode = "123",
        ExpiresAt = expiresAt,
        Servings =
        [
            new() { Source = "test", ProductId = "1", ServingId = "a" },
            new() { Source = "test", ProductId = "1", ServingId = "b" },
        ],
    };

    private static NutritionProduct SourceProduct(string name) => new()
    {
        ProductId = "1",
        Name = name,
        Servings =
        [
            new NutritionServing { ExternalId = "a" },
            new NutritionServing { ExternalId = "b" },
        ],
    };
}
