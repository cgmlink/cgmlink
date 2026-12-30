using CgmLink.Nutrition.OpenFoodFacts.Data;
using CgmLink.Nutrition.OpenFoodFacts.Data.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace CgmLink.Nutrition.OpenFoodFacts.Importer;

public sealed record ImportResult(int ProductsImported, int ServingsImported, int SkippedRows);

public static class ImportRunner
{
    private const decimal KjPerKcal = 4.184m;
    private const double MaxReasonableValue = 1_000_000d;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = false
    };

    public static async Task<ImportResult> RunAsync(
        OpenFoodFactsDbContext dbContext,
        ImporterOptions options,
        CancellationToken cancellationToken = default)
    {
        var pendingMigrations = (await dbContext.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToArray();
        if (pendingMigrations.Length != 0)
        {
            await dbContext.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        using var reader = File.OpenText(options.Path);
        return await ImportAsync(dbContext, reader, options.BatchSize, options.Truncate, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<ImportResult> ImportAsync(
        OpenFoodFactsDbContext dbContext,
        TextReader reader,
        int batchSize,
        bool truncate = false,
        CancellationToken cancellationToken = default)
    {
        if (truncate)
        {
            await dbContext.ProductServings.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await dbContext.Products.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        var productsBatch = new List<Product>(batchSize);
        var servingsBatch = new List<ProductServing>(batchSize * 2);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var productsImported = 0;
        var servingsImported = 0;
        var skipped = 0;

        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            OpenFoodFactsProduct? source;
            try
            {
                source = JsonSerializer.Deserialize<OpenFoodFactsProduct>(line, JsonOptions);
            }
            catch (JsonException)
            {
                skipped++;
                continue;
            }

            var mapped = source is null ? null : MapProduct(source);
            if (mapped is null || !seenIds.Add(mapped.ProductId))
            {
                skipped++;
                continue;
            }

            productsBatch.Add(mapped);
            servingsBatch.AddRange(mapped.Servings);

            if (productsBatch.Count >= batchSize)
            {
                await WriteBatchAsync(dbContext, productsBatch, servingsBatch, cancellationToken).ConfigureAwait(false);
                productsImported += productsBatch.Count;
                servingsImported += servingsBatch.Count;
                productsBatch.Clear();
                servingsBatch.Clear();
            }
        }

        if (productsBatch.Count > 0)
        {
            await WriteBatchAsync(dbContext, productsBatch, servingsBatch, cancellationToken).ConfigureAwait(false);
            productsImported += productsBatch.Count;
            servingsImported += servingsBatch.Count;
        }

        return new ImportResult(productsImported, servingsImported, skipped);
    }

    public static Product? MapProduct(OpenFoodFactsProduct source)
    {
        if (source.Nutriments is null)
        {
            return null;
        }

        var code = Normalize(source.Code);
        var productId = code ?? Normalize(source.Id);
        if (productId is null || productId.Length > 128)
        {
            return null;
        }

        var name = Truncate(Normalize(source.ProductName) ?? Normalize(source.ProductNameEn) ?? Normalize(source.GenericName), 255);
        if (name is null)
        {
            return null;
        }

        var servings = BuildServings(productId, source);
        if (servings.Count == 0)
        {
            return null;
        }

        return new Product
        {
            ProductId = productId,
            Code = code is { Length: <= 64 } ? code : null,
            Name = name,
            Servings = servings
        };
    }

    private static List<ProductServing> BuildServings(string productId, OpenFoodFactsProduct source)
    {
        var n = source.Nutriments!;
        var servings = new List<ProductServing>(2);

        var baseUnit = string.Equals(source.NutritionDataPer?.Trim(), "100ml", StringComparison.OrdinalIgnoreCase)
            ? "ml"
            : "g";

        var kcal100 = ResolveKcal(n.EnergyKcal100g, n.EnergyKj100g, n.Energy100g, n.EnergyUnit);
        var carbs100 = ToDecimal(n.Carbohydrates100g);
        var protein100 = ToDecimal(n.Proteins100g);
        var fat100 = ToDecimal(n.Fat100g);

        if (kcal100.HasValue || carbs100.HasValue || protein100.HasValue || fat100.HasValue)
        {
            servings.Add(new ProductServing
            {
                ProductId = productId,
                ServingId = $"100{baseUnit}",
                Description = $"100 {baseUnit}",
                ServingAmount = 100m,
                ServingUnit = baseUnit,
                Calories = kcal100 ?? 0m,
                Carbs = carbs100 ?? 0m,
                Protein = protein100 ?? 0m,
                Fat = fat100 ?? 0m
            });
        }

        var servingQty = ToPositiveDecimal(source.ServingQuantity);
        var kcalServing = ResolveKcal(n.EnergyKcalServing, n.EnergyKjServing, n.EnergyServing, n.EnergyUnit)
            ?? Scale(kcal100, servingQty);
        var carbsServing = ToDecimal(n.CarbohydratesServing) ?? Scale(carbs100, servingQty);
        var proteinServing = ToDecimal(n.ProteinsServing) ?? Scale(protein100, servingQty);
        var fatServing = ToDecimal(n.FatServing) ?? Scale(fat100, servingQty);

        var hasServingInfo = servingQty.HasValue || !string.IsNullOrWhiteSpace(source.ServingSize);
        if (hasServingInfo && (kcalServing.HasValue || carbsServing.HasValue || proteinServing.HasValue || fatServing.HasValue))
        {
            var servingUnit = Truncate(Normalize(source.ServingQuantityUnit), 64) ?? (servingQty.HasValue ? baseUnit : null);
            var description = Truncate(Normalize(source.ServingSize), 255)
                ?? (servingQty.HasValue
                    ? $"{servingQty.Value.ToString("0.####", CultureInfo.InvariantCulture)} {servingUnit}".Trim()
                    : "1 serving");

            servings.Add(new ProductServing
            {
                ProductId = productId,
                ServingId = "serving",
                Description = description,
                ServingAmount = servingQty,
                ServingUnit = servingUnit,
                Calories = kcalServing ?? 0m,
                Carbs = carbsServing ?? 0m,
                Protein = proteinServing ?? 0m,
                Fat = fatServing ?? 0m
            });
        }

        return servings;
    }

    private static decimal? ResolveKcal(double? energyKcal, double? energyKj, double? energy, string? energyUnit)
    {
        if (ToDecimal(energyKcal) is { } kcal)
        {
            return kcal;
        }

        if (ToDecimal(energyKj) is { } kj)
        {
            return Math.Round(kj / KjPerKcal, 4, MidpointRounding.AwayFromZero);
        }

        if (ToDecimal(energy) is { } rawEnergy)
        {
            return string.Equals(energyUnit?.Trim(), "kcal", StringComparison.OrdinalIgnoreCase)
                ? rawEnergy
                : Math.Round(rawEnergy / KjPerKcal, 4, MidpointRounding.AwayFromZero);
        }

        return null;
    }

    private static decimal? Scale(decimal? per100, decimal? servingQty) =>
        per100.HasValue && servingQty.HasValue
            ? Math.Round(per100.Value * servingQty.Value / 100m, 4, MidpointRounding.AwayFromZero)
            : null;

    private static decimal? ToDecimal(double? value) =>
        value is double v && double.IsFinite(v) && v >= 0 && v <= MaxReasonableValue
            ? Math.Round((decimal)v, 4, MidpointRounding.AwayFromZero)
            : null;

    private static decimal? ToPositiveDecimal(double? value) =>
        value is double v && double.IsFinite(v) && v > 0 && v <= MaxReasonableValue
            ? Math.Round((decimal)v, 4, MidpointRounding.AwayFromZero)
            : null;

    private static string? Normalize(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static string? Truncate(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : value[..maxLength];

    private static async Task WriteBatchAsync(
        OpenFoodFactsDbContext dbContext,
        List<Product> products,
        List<ProductServing> servings,
        CancellationToken cancellationToken)
    {
        if (dbContext.Database.IsSqlServer())
        {
            await BulkCopySqlServerAsync(dbContext, products, servings, cancellationToken).ConfigureAwait(false);
            return;
        }

        await dbContext.Products.AddRangeAsync(products, cancellationToken).ConfigureAwait(false);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        dbContext.ChangeTracker.Clear();
    }

    [ExcludeFromCodeCoverage]
    private static async Task BulkCopySqlServerAsync(
        OpenFoodFactsDbContext dbContext,
        List<Product> products,
        List<ProductServing> servings,
        CancellationToken cancellationToken)
    {
        var connection = (SqlConnection)dbContext.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            using var productsTable = BuildProductsTable(products);
            using var productsCopy = new SqlBulkCopy(connection)
            {
                DestinationTableName = "dbo.products",
                BatchSize = products.Count
            };
            productsCopy.ColumnMappings.Add(nameof(Product.ProductId), nameof(Product.ProductId));
            productsCopy.ColumnMappings.Add(nameof(Product.Code), nameof(Product.Code));
            productsCopy.ColumnMappings.Add(nameof(Product.Name), nameof(Product.Name));
            await productsCopy.WriteToServerAsync(productsTable, cancellationToken).ConfigureAwait(false);

            using var servingsTable = BuildServingsTable(servings);
            using var servingsCopy = new SqlBulkCopy(connection)
            {
                DestinationTableName = "dbo.product_servings",
                BatchSize = servings.Count
            };
            servingsCopy.ColumnMappings.Add(nameof(ProductServing.ProductId), nameof(ProductServing.ProductId));
            servingsCopy.ColumnMappings.Add(nameof(ProductServing.ServingId), nameof(ProductServing.ServingId));
            servingsCopy.ColumnMappings.Add(nameof(ProductServing.Description), nameof(ProductServing.Description));
            servingsCopy.ColumnMappings.Add(nameof(ProductServing.ServingAmount), nameof(ProductServing.ServingAmount));
            servingsCopy.ColumnMappings.Add(nameof(ProductServing.ServingUnit), nameof(ProductServing.ServingUnit));
            servingsCopy.ColumnMappings.Add(nameof(ProductServing.Calories), nameof(ProductServing.Calories));
            servingsCopy.ColumnMappings.Add(nameof(ProductServing.Carbs), nameof(ProductServing.Carbs));
            servingsCopy.ColumnMappings.Add(nameof(ProductServing.Protein), nameof(ProductServing.Protein));
            servingsCopy.ColumnMappings.Add(nameof(ProductServing.Fat), nameof(ProductServing.Fat));
            await servingsCopy.WriteToServerAsync(servingsTable, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (openedHere)
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }
    }

    internal static DataTable BuildProductsTable(List<Product> products)
    {
        var table = new DataTable();
        table.Columns.Add(nameof(Product.ProductId), typeof(string));
        table.Columns.Add(nameof(Product.Code), typeof(string));
        table.Columns.Add(nameof(Product.Name), typeof(string));

        foreach (var p in products)
        {
            table.Rows.Add(p.ProductId, (object?)p.Code ?? DBNull.Value, p.Name);
        }

        return table;
    }

    internal static DataTable BuildServingsTable(List<ProductServing> servings)
    {
        var table = new DataTable();
        table.Columns.Add(nameof(ProductServing.ProductId), typeof(string));
        table.Columns.Add(nameof(ProductServing.ServingId), typeof(string));
        table.Columns.Add(nameof(ProductServing.Description), typeof(string));
        table.Columns.Add(nameof(ProductServing.ServingAmount), typeof(decimal));
        table.Columns.Add(nameof(ProductServing.ServingUnit), typeof(string));
        table.Columns.Add(nameof(ProductServing.Calories), typeof(decimal));
        table.Columns.Add(nameof(ProductServing.Carbs), typeof(decimal));
        table.Columns.Add(nameof(ProductServing.Protein), typeof(decimal));
        table.Columns.Add(nameof(ProductServing.Fat), typeof(decimal));

        foreach (var s in servings)
        {
            table.Rows.Add(
                s.ProductId,
                s.ServingId,
                (object?)s.Description ?? DBNull.Value,
                (object?)s.ServingAmount ?? DBNull.Value,
                (object?)s.ServingUnit ?? DBNull.Value,
                s.Calories,
                s.Carbs,
                s.Protein,
                s.Fat);
        }

        return table;
    }
}
