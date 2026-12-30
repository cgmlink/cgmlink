using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CgmLink.Nutrition.OpenFoodFacts.Data.Migrators.MSSQL;

public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<OpenFoodFactsDbContext>
{
    public OpenFoodFactsDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<OpenFoodFactsDbContext>();
        optionsBuilder.UseSqlServer(
            "Server=(localdb)\\mssqllocaldb;Database=CgmLinkOpenFoodFactsDesignTime;Trusted_Connection=True;",
            sql => sql.MigrationsAssembly(typeof(DesignTimeDbContextFactory).Assembly.GetName().Name));

        return new OpenFoodFactsDbContext(optionsBuilder.Options);
    }
}
