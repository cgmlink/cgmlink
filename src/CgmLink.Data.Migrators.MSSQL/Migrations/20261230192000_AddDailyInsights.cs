using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CgmLink.Data.Migrators.MSSQL.Migrations
{
    /// <inheritdoc />
    public partial class AddDailyInsights : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "daily_insights",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DateUtc = table.Column<DateOnly>(type: "date", nullable: false),
                    AggregatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReadingCount = table.Column<int>(type: "int", nullable: false),
                    SumGlucose = table.Column<double>(type: "float", nullable: false),
                    M2 = table.Column<double>(type: "float", nullable: false),
                    MinutesLow = table.Column<int>(type: "int", nullable: false),
                    MinutesInRange = table.Column<int>(type: "int", nullable: false),
                    MinutesHigh = table.Column<int>(type: "int", nullable: false),
                    MinutesVeryHigh = table.Column<int>(type: "int", nullable: false),
                    HypoEventCount = table.Column<int>(type: "int", nullable: false),
                    LongestInRangeStreakMinutes = table.Column<int>(type: "int", nullable: false),
                    StartsInRange = table.Column<bool>(type: "bit", nullable: false),
                    EndsInRange = table.Column<bool>(type: "bit", nullable: false),
                    LeadingInRangeMinutes = table.Column<int>(type: "int", nullable: false),
                    TrailingInRangeMinutes = table.Column<int>(type: "int", nullable: false),
                    StartsHypo = table.Column<bool>(type: "bit", nullable: false),
                    EndsHypo = table.Column<bool>(type: "bit", nullable: false),
                    HourlyBucketsJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TotalCalories = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TotalCarbs = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TotalProtein = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TotalFat = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    HasFoodTreatment = table.Column<bool>(type: "bit", nullable: false),
                    TotalBasalUnits = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TotalBolusUnits = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    IcrRatioSum = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    IcrTreatmentCount = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_daily_insights", x => x.Id);
                    table.ForeignKey(
                        name: "FK_daily_insights_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_daily_insights_UserId_DateUtc",
                table: "daily_insights",
                columns: new[] { "UserId", "DateUtc" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "daily_insights");
        }
    }
}
