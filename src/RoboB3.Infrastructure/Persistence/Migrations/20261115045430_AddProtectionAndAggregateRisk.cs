using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoboB3.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProtectionAndAggregateRisk : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "MaxAggregateRiskPercent",
                schema: "robo",
                table: "RiskSettings",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 3m);

            migrationBuilder.AddColumn<decimal>(
                name: "MaxCorrelatedRiskPercent",
                schema: "robo",
                table: "RiskSettings",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 60m);

            migrationBuilder.AddColumn<string>(
                name: "ProtectionVersion",
                schema: "robo",
                table: "PaperPositions",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RiskPerUnit",
                schema: "robo",
                table: "PaperPositions",
                type: "decimal(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MaxAggregateRiskPercent",
                schema: "robo",
                table: "RiskSettings");

            migrationBuilder.DropColumn(
                name: "MaxCorrelatedRiskPercent",
                schema: "robo",
                table: "RiskSettings");

            migrationBuilder.DropColumn(
                name: "ProtectionVersion",
                schema: "robo",
                table: "PaperPositions");

            migrationBuilder.DropColumn(
                name: "RiskPerUnit",
                schema: "robo",
                table: "PaperPositions");
        }
    }
}
