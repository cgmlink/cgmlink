using System.Diagnostics.CodeAnalysis;
using CgmLink.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace CgmLink.Data;

[ExcludeFromCodeCoverage]
public class CgmLinkDbContext : DbContext
{
    public DbSet<User> Users { get; set; }
    public DbSet<Patient> Patients { get; set; }
    public DbSet<Reading> Readings { get; set; }
    public DbSet<Insulin> Insulins { get; set; }
    public DbSet<Sensor> Sensors { get; set; }
    public DbSet<AlarmRule> AlarmRules { get; set; }
    public DbSet<Pen> Pens { get; set; }
    public DbSet<Ingredient> Ingredients { get; set; }
    public DbSet<IngredientServing> IngredientServings { get; set; }
    public DbSet<NutritionIngredient> NutritionIngredients { get; set; }
    public DbSet<NutritionServing> NutritionServings { get; set; }
    public DbSet<Meal> Meals { get; set; }
    public DbSet<MealIngredient> MealIngredients { get; set; }
    public DbSet<MealNutritionIngredient> MealNutritionIngredients { get; set; }
    public DbSet<Injection> Injections { get; set; }
    public DbSet<Treatment> Treatments { get; set; }
    public DbSet<TreatmentMeal> TreatmentMeals { get; set; }
    public DbSet<TreatmentIngredient> TreatmentIngredients { get; set; }
    public DbSet<TreatmentNutritionIngredient> TreatmentNutritionIngredients { get; set; }
    public DbSet<DailyInsight> DailyInsights { get; set; }

    public CgmLinkDbContext(DbContextOptions<CgmLinkDbContext> options) : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<DailyInsight>(entity =>
        {
            entity.HasIndex(d => new { d.UserId, d.DateUtc }).IsUnique();
            entity.HasOne(d => d.User)
                .WithMany()
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.Property(d => d.TotalCalories).HasPrecision(18, 2);
            entity.Property(d => d.TotalCarbs).HasPrecision(18, 2);
            entity.Property(d => d.TotalProtein).HasPrecision(18, 2);
            entity.Property(d => d.TotalFat).HasPrecision(18, 2);
            entity.Property(d => d.TotalBasalUnits).HasPrecision(18, 2);
            entity.Property(d => d.TotalBolusUnits).HasPrecision(18, 2);
            entity.Property(d => d.IcrRatioSum).HasPrecision(18, 6);
        });
    }
}
