using CgmLink.Nutrition.Caching.Ef;
using Microsoft.EntityFrameworkCore;
using CachedProduct = CgmLink.Nutrition.Caching.Entities.NutritionProduct;
using CachedServing = CgmLink.Nutrition.Caching.Entities.NutritionServing;

namespace CgmLink.Nutrition.Tests;

[TestFixture]
internal sealed class NutritionCacheComplianceTests
{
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

        Assert.Multiple(() =>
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
        });
    }
}
