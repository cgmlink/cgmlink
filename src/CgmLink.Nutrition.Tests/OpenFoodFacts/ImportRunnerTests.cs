#nullable enable
using CgmLink.Nutrition.OpenFoodFacts.Data;
using CgmLink.Nutrition.OpenFoodFacts.Data.Migrators.MSSQL;
using CgmLink.Nutrition.OpenFoodFacts.Importer;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace CgmLink.Nutrition.Tests.OpenFoodFacts;

[TestFixture]
public class ImportRunnerTests
{
    [Test]
    public void MapProduct_Maps_100g_And_Explicit_Serving()
    {
        var source = new OpenFoodFactsProduct
        {
            Id = "3017624010701",
            Code = "3017624010701",
            ProductName = "Nutella",
            ServingSize = "15 g (1 tbsp)",
            ServingQuantity = 15,
            ServingQuantityUnit = "g",
            Nutriments = new OpenFoodFactsNutriments
            {
                EnergyKcal100g = 539,
                Carbohydrates100g = 57.5,
                Proteins100g = 6.3,
                Fat100g = 30.9,
                EnergyKcalServing = 80.9,
                CarbohydratesServing = 8.63,
                ProteinsServing = 0.95,
                FatServing = 4.64
            }
        };

        var product = ImportRunner.MapProduct(source);

        Assert.That(product, Is.Not.Null);
        Assert.That(product!.ProductId, Is.EqualTo("3017624010701"));
        Assert.That(product.Code, Is.EqualTo("3017624010701"));
        Assert.That(product.Name, Is.EqualTo("Nutella"));
        Assert.That(product.Servings, Has.Count.EqualTo(2));

        var per100 = product.Servings.Single(s => s.ServingId == "100g");
        Assert.That(per100.Description, Is.EqualTo("100 g"));
        Assert.That(per100.ServingAmount, Is.EqualTo(100m));
        Assert.That(per100.ServingUnit, Is.EqualTo("g"));
        Assert.That(per100.Calories, Is.EqualTo(539m));
        Assert.That(per100.Carbs, Is.EqualTo(57.5m));
        Assert.That(per100.Protein, Is.EqualTo(6.3m));
        Assert.That(per100.Fat, Is.EqualTo(30.9m));

        var serving = product.Servings.Single(s => s.ServingId == "serving");
        Assert.That(serving.Description, Is.EqualTo("15 g (1 tbsp)"));
        Assert.That(serving.ServingAmount, Is.EqualTo(15m));
        Assert.That(serving.ServingUnit, Is.EqualTo("g"));
        Assert.That(serving.Calories, Is.EqualTo(80.9m));
        Assert.That(serving.Carbs, Is.EqualTo(8.63m));
        Assert.That(serving.Protein, Is.EqualTo(0.95m));
        Assert.That(serving.Fat, Is.EqualTo(4.64m));
    }

    [Test]
    public void MapProduct_Scales_Missing_Serving_Macros_And_Converts_Kj_To_Kcal()
    {
        var source = new OpenFoodFactsProduct
        {
            Code = "5000159461122",
            ProductNameEn = "Oat Drink",
            NutritionDataPer = "100ml",
            ServingQuantity = 250,
            ServingQuantityUnit = "ml",
            Nutriments = new OpenFoodFactsNutriments
            {
                EnergyKj100g = 209.2, // 50 kcal
                Carbohydrates100g = 6.6,
                Proteins100g = 1.0,
                Fat100g = 1.5
            }
        };

        var product = ImportRunner.MapProduct(source);

        Assert.That(product, Is.Not.Null);
        Assert.That(product!.Name, Is.EqualTo("Oat Drink"));

        var per100 = product.Servings.Single(s => s.ServingId == "100ml");
        Assert.That(per100.Description, Is.EqualTo("100 ml"));
        Assert.That(per100.ServingUnit, Is.EqualTo("ml"));
        Assert.That(per100.Calories, Is.EqualTo(50m));

        var serving = product.Servings.Single(s => s.ServingId == "serving");
        Assert.That(serving.Description, Is.EqualTo("250 ml"));
        Assert.That(serving.Calories, Is.EqualTo(125m));
        Assert.That(serving.Carbs, Is.EqualTo(16.5m));
        Assert.That(serving.Protein, Is.EqualTo(2.5m));
        Assert.That(serving.Fat, Is.EqualTo(3.75m));
    }

    [Test]
    public async Task ImportAsync_Parses_Jsonl_Handles_Dirty_Rows_Duplicates_And_Truncate()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<OpenFoodFactsDbContext>()
            .UseSqlite(connection)
            .Options;

        await using var db = new OpenFoodFactsDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var jsonl = """
            {"code":"111","product_name":"Apple","serving_size":"1 medium (182 g)","serving_quantity":"182","serving_quantity_unit":"g","nutriments":{"energy-kcal_100g":"52","carbohydrates_100g":"13.8","proteins_100g":"","fat_100g":0.2}}
            {"code":"111","product_name":"Duplicate Apple","nutriments":{"energy-kcal_100g":52}}
            {"code":"222","product_name":"No Nutriments"}
            not-valid-json
            {"code":"333","product_name":"","nutriments":{"energy-kcal_100g":100}}
            {"_id":"id-444","code":"444","product_name":"Milk","nutrition_data_per":"100ml","nutriments":{"energy-kcal_100g":46,"carbohydrates_100g":4.8,"proteins_100g":3.4,"fat_100g":1.5}}
            """;

        var result = await ImportRunner.ImportAsync(db, new StringReader(jsonl), batchSize: 1);

        Assert.That(result.ProductsImported, Is.EqualTo(2));
        Assert.That(result.ServingsImported, Is.EqualTo(3));
        Assert.That(result.SkippedRows, Is.EqualTo(4));

        var apple = await db.Products.Include(p => p.Servings).SingleAsync(p => p.Code == "111");
        Assert.That(apple.Servings, Has.Count.EqualTo(2));
        Assert.That(apple.Servings.Single(s => s.ServingId == "100g").Protein, Is.EqualTo(0m));
        Assert.That(apple.Servings.Single(s => s.ServingId == "serving").Description, Is.EqualTo("1 medium (182 g)"));

        var secondPass = await ImportRunner.ImportAsync(
            db,
            new StringReader("""{"code":"999","product_name":"Banana","nutriments":{"energy-kcal_100g":89,"carbohydrates_100g":22.8}}"""),
            batchSize: 10,
            truncate: true);

        Assert.That(secondPass.ProductsImported, Is.EqualTo(1));
        Assert.That(await db.Products.CountAsync(), Is.EqualTo(1));
        Assert.That(await db.ProductServings.CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public void ImporterOptions_Parse_Reads_Args_And_Config()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["OpenFoodFacts:Path"] = "/tmp/off.jsonl" })
            .Build();

        var parsed = ImporterOptions.Parse(["--batch-size", "500", "--truncate"], config);

        Assert.That(parsed.Path, Is.EqualTo("/tmp/off.jsonl"));
        Assert.That(parsed.BatchSize, Is.EqualTo(500));
        Assert.That(parsed.Truncate, Is.True);
    }

    [Test]
    public void Migrations_Have_No_Pending_Model_Changes()
    {
        using var db = new DesignTimeDbContextFactory().CreateDbContext([]);

        Assert.That(db.Database.HasPendingModelChanges(), Is.False);
    }
}
