using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics.CodeAnalysis;

namespace CgmLink.Nutrition.OpenFoodFacts.Data.Entities;

[ExcludeFromCodeCoverage]
[Table("products")]
public class Product
{
    [MaxLength(128)]
    public required string ProductId { get; set; }

    [MaxLength(64)]
    public string? Code { get; set; }

    [MaxLength(255)]
    public required string Name { get; set; }

    public ICollection<ProductServing> Servings { get; set; } = [];
}
