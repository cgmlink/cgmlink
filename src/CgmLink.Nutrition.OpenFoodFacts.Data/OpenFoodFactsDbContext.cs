using CgmLink.Nutrition.OpenFoodFacts.Data.Entities;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics.CodeAnalysis;

namespace CgmLink.Nutrition.OpenFoodFacts.Data;

[ExcludeFromCodeCoverage]
public class OpenFoodFactsDbContext : DbContext
{
    public DbSet<Product> Products { get; set; }

    public DbSet<ProductServing> ProductServings { get; set; }

    public OpenFoodFactsDbContext(DbContextOptions<OpenFoodFactsDbContext> options) : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Product>(entity =>
        {
            entity.HasKey(p => p.ProductId);
            entity.HasIndex(p => p.Code);
        });

        modelBuilder.Entity<ProductServing>(entity =>
        {
            entity.HasKey(s => new { s.ProductId, s.ServingId });
            entity.Property(s => s.ServingAmount).HasPrecision(18, 4);
            entity.Property(s => s.Calories).HasPrecision(18, 4);
            entity.Property(s => s.Carbs).HasPrecision(18, 4);
            entity.Property(s => s.Protein).HasPrecision(18, 4);
            entity.Property(s => s.Fat).HasPrecision(18, 4);
            entity.HasOne(s => s.Product)
                .WithMany(p => p.Servings)
                .HasForeignKey(s => s.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
