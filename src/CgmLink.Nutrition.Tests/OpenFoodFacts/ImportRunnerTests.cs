#nullable enable
using CgmLink.Nutrition.OpenFoodFacts.Data;
using CgmLink.Nutrition.OpenFoodFacts.Data.Entities;
using CgmLink.Nutrition.OpenFoodFacts.Data.Migrators.MSSQL;
using CgmLink.Nutrition.OpenFoodFacts.Importer;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using System.Text.Json;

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
        using (Assert.EnterMultipleScope())
        {
            Assert.That(product!.ProductId, Is.EqualTo("3017624010701"));
            Assert.That(product.Code, Is.EqualTo("3017624010701"));
            Assert.That(product.Name, Is.EqualTo("Nutella"));
            Assert.That(product.Servings, Has.Count.EqualTo(2));
        }

        var per100 = product.Servings.Single(s => s.ServingId == "100g");
        var serving = product.Servings.Single(s => s.ServingId == "serving");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(per100.Description, Is.EqualTo("100 g"));
            Assert.That(per100.ServingAmount, Is.EqualTo(100m));
            Assert.That(per100.ServingUnit, Is.EqualTo("g"));
            Assert.That(per100.Calories, Is.EqualTo(539m));
            Assert.That(per100.Carbs, Is.EqualTo(57.5m));
            Assert.That(per100.Protein, Is.EqualTo(6.3m));
            Assert.That(per100.Fat, Is.EqualTo(30.9m));

            Assert.That(serving.Description, Is.EqualTo("15 g (1 tbsp)"));
            Assert.That(serving.ServingAmount, Is.EqualTo(15m));
            Assert.That(serving.ServingUnit, Is.EqualTo("g"));
            Assert.That(serving.Calories, Is.EqualTo(80.9m));
            Assert.That(serving.Carbs, Is.EqualTo(8.63m));
            Assert.That(serving.Protein, Is.EqualTo(0.95m));
            Assert.That(serving.Fat, Is.EqualTo(4.64m));
        }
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
        var per100 = product!.Servings.Single(s => s.ServingId == "100ml");
        var serving = product.Servings.Single(s => s.ServingId == "serving");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(product.Name, Is.EqualTo("Oat Drink"));
            Assert.That(per100.Description, Is.EqualTo("100 ml"));
            Assert.That(per100.ServingUnit, Is.EqualTo("ml"));
            Assert.That(per100.Calories, Is.EqualTo(50m));

            Assert.That(serving.Description, Is.EqualTo("250 ml"));
            Assert.That(serving.Calories, Is.EqualTo(125m));
            Assert.That(serving.Carbs, Is.EqualTo(16.5m));
            Assert.That(serving.Protein, Is.EqualTo(2.5m));
            Assert.That(serving.Fat, Is.EqualTo(3.75m));
        }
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
        var apple = await db.Products.Include(p => p.Servings).SingleAsync(p => p.Code == "111");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.ProductsImported, Is.EqualTo(2));
            Assert.That(result.ServingsImported, Is.EqualTo(3));
            Assert.That(result.SkippedRows, Is.EqualTo(4));
            Assert.That(apple.Servings, Has.Count.EqualTo(2));
            Assert.That(apple.Servings.Single(s => s.ServingId == "100g").Protein, Is.Zero);
            Assert.That(apple.Servings.Single(s => s.ServingId == "serving").Description, Is.EqualTo("1 medium (182 g)"));
        }

        var secondPass = await ImportRunner.ImportAsync(
            db,
            new StringReader("""{"code":"999","product_name":"Banana","nutriments":{"energy-kcal_100g":89,"carbohydrates_100g":22.8}}"""),
            batchSize: 10,
            truncate: true);

        var remainingProducts = await db.Products.CountAsync();
        var remainingServings = await db.ProductServings.CountAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(secondPass.ProductsImported, Is.EqualTo(1));
            Assert.That(remainingProducts, Is.EqualTo(1));
            Assert.That(remainingServings, Is.EqualTo(1));
        }
    }

    [Test]
    public void ImporterOptions_Parse_Reads_Args_And_Config()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["OpenFoodFacts:Path"] = "/tmp/off.jsonl" })
            .Build();

        var parsed = ImporterOptions.Parse(["--batch-size", "500", "--truncate"], config);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(parsed.Path, Is.EqualTo("/tmp/off.jsonl"));
            Assert.That(parsed.BatchSize, Is.EqualTo(500));
            Assert.That(parsed.Truncate, Is.True);
        }
    }

    [Test]
    public void Migrations_Have_No_Pending_Model_Changes()
    {
        using var db = new DesignTimeDbContextFactory().CreateDbContext([]);

        Assert.That(db.Database.HasPendingModelChanges(), Is.False);
    }

    [Test]
    public void MapProduct_Covers_Fallbacks_Truncation_And_Invalid_Values()
    {
        var longName = new string('A', 300);
        var kcalFallback = ImportRunner.MapProduct(new OpenFoodFactsProduct
        {
            Id = "id-only",
            GenericName = longName,
            ServingSize = "1 bar",
            Nutriments = new OpenFoodFactsNutriments
            {
                EnergyUnit = "kcal",
                Energy100g = 200,
                EnergyServing = 80
            }
        });

        Assert.That(kcalFallback, Is.Not.Null);
        var barServing = kcalFallback!.Servings.Single(s => s.ServingId == "serving");

        var kjFallback = ImportRunner.MapProduct(new OpenFoodFactsProduct
        {
            Code = new string('1', 70),
            ProductName = "Juice",
            Nutriments = new OpenFoodFactsNutriments { Energy100g = 418.4 }
        });

        Assert.That(kjFallback, Is.Not.Null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(kcalFallback.ProductId, Is.EqualTo("id-only"));
            Assert.That(kcalFallback.Code, Is.Null);
            Assert.That(kcalFallback.Name, Has.Length.EqualTo(255));
            Assert.That(kcalFallback.Servings.Single(s => s.ServingId == "100g").Calories, Is.EqualTo(200m));
            Assert.That(barServing.Description, Is.EqualTo("1 bar"));
            Assert.That(barServing.ServingAmount, Is.Null);
            Assert.That(barServing.ServingUnit, Is.Null);
            Assert.That(barServing.Calories, Is.EqualTo(80m));

            Assert.That(kjFallback!.Code, Is.Null);
            Assert.That(kjFallback.Servings.Single().Calories, Is.EqualTo(100m));

            Assert.That(ImportRunner.MapProduct(new OpenFoodFactsProduct { Code = "1", ProductName = "X" }), Is.Null);
            Assert.That(ImportRunner.MapProduct(new OpenFoodFactsProduct { ProductName = "X", Nutriments = new() { EnergyKcal100g = 10 } }), Is.Null);
            Assert.That(ImportRunner.MapProduct(new OpenFoodFactsProduct { Id = new string('x', 129), ProductName = "X", Nutriments = new() { EnergyKcal100g = 10 } }), Is.Null);
            Assert.That(ImportRunner.MapProduct(new OpenFoodFactsProduct
            {
                Code = "bad",
                ProductName = "Bad",
                ServingQuantity = -5,
                Nutriments = new() { EnergyKcal100g = -1, Carbohydrates100g = double.NaN, Proteins100g = 2_000_000 }
            }), Is.Null);
        }
    }

    [Test]
    public async Task RunAsync_Imports_From_File_And_Handles_Blank_Lines()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(tempFile,
                "\n   \n{\"code\":\"555\",\"product_name\":\"Oats\",\"nutriments\":{\"energy-kcal_100g\":389,\"carbohydrates_100g\":66.3}}\n");

            await using var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<OpenFoodFactsDbContext>()
                .UseSqlite(connection)
                .Options;

            await using var db = new OpenFoodFactsDbContext(options);
            await db.Database.EnsureCreatedAsync();

            var result = await ImportRunner.RunAsync(db, new ImporterOptions(tempFile, 10, Truncate: false));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.ProductsImported, Is.EqualTo(1));
                Assert.That(result.ServingsImported, Is.EqualTo(1));
            }
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Test]
    public void BuildDataTables_Populate_Rows_And_DbNulls()
    {
        var productsTable = ImportRunner.BuildProductsTable(
        [
            new Product { ProductId = "1", Code = "1", Name = "WithCode" },
            new Product { ProductId = "2", Code = null, Name = "NoCode" }
        ]);

        var servingsTable = ImportRunner.BuildServingsTable(
        [
            new ProductServing { ProductId = "1", ServingId = "100g", Description = "100 g", ServingAmount = 100m, ServingUnit = "g", Calories = 10m, Carbs = 2m, Protein = 1m, Fat = 0.5m },
            new ProductServing { ProductId = "2", ServingId = "serving", Description = null, ServingAmount = null, ServingUnit = null }
        ]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(productsTable.Rows, Has.Count.EqualTo(2));
            Assert.That(productsTable.Rows[0]["Code"], Is.EqualTo("1"));
            Assert.That(productsTable.Rows[1]["Code"], Is.EqualTo(DBNull.Value));

            Assert.That(servingsTable.Rows, Has.Count.EqualTo(2));
            Assert.That(servingsTable.Rows[0]["ServingAmount"], Is.EqualTo(100m));
            Assert.That(servingsTable.Rows[1]["Description"], Is.EqualTo(DBNull.Value));
            Assert.That(servingsTable.Rows[1]["ServingAmount"], Is.EqualTo(DBNull.Value));
            Assert.That(servingsTable.Rows[1]["ServingUnit"], Is.EqualTo(DBNull.Value));
        }
    }

    [Test]
    public void ImporterOptions_Parse_Handles_Path_Arg_And_Validation_Errors()
    {
        var emptyConfig = new ConfigurationBuilder().Build();

        var parsed = ImporterOptions.Parse(["--path", "/data/off.jsonl"], emptyConfig);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(parsed.Path, Is.EqualTo("/data/off.jsonl"));
            Assert.That(parsed.BatchSize, Is.EqualTo(10000));
            Assert.That(parsed.Truncate, Is.False);

            Assert.Throws<InvalidOperationException>(() => ImporterOptions.Parse([], emptyConfig));
            Assert.Throws<InvalidOperationException>(() => ImporterOptions.Parse(["--path"], emptyConfig));
            Assert.Throws<InvalidOperationException>(() => ImporterOptions.Parse(["--path", "   "], emptyConfig));
            Assert.Throws<InvalidOperationException>(() => ImporterOptions.Parse(["--path", "/data/off.jsonl", "--batch-size", "0"], emptyConfig));
        }
    }

    [Test]
    public void OpenFoodFactsProduct_Converter_Handles_Unexpected_Tokens_And_Serialization()
    {
        var deserialized = JsonSerializer.Deserialize<OpenFoodFactsProduct>(
            """{"code":"777","serving_quantity":{"nested":1},"nutriments":{"energy-kcal_100g":[1,2],"carbohydrates_100g":true,"proteins_100g":null,"fat_100g":"3.5"}}""");

        Assert.That(deserialized, Is.Not.Null);
        var roundTrip = JsonSerializer.Serialize(deserialized);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(deserialized!.ServingQuantity, Is.Null);
            Assert.That(deserialized.Nutriments!.EnergyKcal100g, Is.Null);
            Assert.That(deserialized.Nutriments.Carbohydrates100g, Is.Null);
            Assert.That(deserialized.Nutriments.Proteins100g, Is.Null);
            Assert.That(deserialized.Nutriments.Fat100g, Is.EqualTo(3.5));
            Assert.That(roundTrip, Does.Contain("3.5"));
        }
    }
}
