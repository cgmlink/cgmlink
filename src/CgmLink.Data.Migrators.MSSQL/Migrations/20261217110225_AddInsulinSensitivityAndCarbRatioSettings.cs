using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CgmLink.Data.Migrators.MSSQL.Migrations;

/// <inheritdoc />
public partial class _20261217110225_AddInsulinSensitivityAndCarbRatioSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<double>(
            name: "InsulinSensitivityFactor",
            table: "user_settings",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "InsulinToCarbRatio",
            table: "user_settings",
            type: "float",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "InsulinSensitivityFactor",
            table: "user_settings");

        migrationBuilder.DropColumn(
            name: "InsulinToCarbRatio",
            table: "user_settings");
    }
}
