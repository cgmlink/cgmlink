using CgmLink.Nutrition.OpenFoodFacts.Data;
using CgmLink.Nutrition.OpenFoodFacts.Importer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var host = Host.CreateDefaultBuilder(args)
    .ConfigureAppConfiguration(configuration => configuration.AddUserSecrets<Program>())
    .ConfigureServices((context, services) =>
    {
        services.AddDbContext<OpenFoodFactsDbContext>((_, options) =>
        {
            options.UseSqlServer(
                context.Configuration.GetConnectionString("DefaultConnection"),
                sql => sql.MigrationsAssembly("CgmLink.Nutrition.OpenFoodFacts.Data.Migrators.MSSQL"));
        });
    })
    .Build();

var importerOptions = ImporterOptions.Parse(args, host.Services.GetRequiredService<IConfiguration>());

using var scope = host.Services.CreateScope();
var dbContext = scope.ServiceProvider.GetRequiredService<OpenFoodFactsDbContext>();

var result = await ImportRunner.RunAsync(dbContext, importerOptions);
Console.WriteLine(
    $"Imported {result.ProductsImported} products and {result.ServingsImported} servings ({result.SkippedRows} skipped).");
