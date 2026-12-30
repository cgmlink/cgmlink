using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CgmLink.Nutrition.OpenFoodFacts.Data.Migrators.MSSQL.Migrations
{
    /// <inheritdoc />
    public partial class ProductNameFullTextIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            var sql = """
                      CREATE FULLTEXT CATALOG FTCOpenFoodFactsProducts AS DEFAULT;

                      CREATE FULLTEXT INDEX ON dbo.products(Name)
                        KEY INDEX PK_products ON FTCOpenFoodFactsProducts
                        WITH STOPLIST = OFF, CHANGE_TRACKING AUTO;
                      """;
            migrationBuilder.Sql(sql, suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            var sql = """
                      DROP FULLTEXT INDEX ON dbo.products;
                      DROP FULLTEXT CATALOG FTCOpenFoodFactsProducts;
                      """;
            migrationBuilder.Sql(sql, suppressTransaction: true);
        }
    }
}
