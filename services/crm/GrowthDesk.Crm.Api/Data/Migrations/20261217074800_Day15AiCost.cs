using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day15AiCost : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "AiCostUsd",
                schema: "crm",
                table: "calls",
                type: "numeric(12,6)",
                precision: 12,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AiInputTokens",
                schema: "crm",
                table: "calls",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AiOutputTokens",
                schema: "crm",
                table: "calls",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AnalysisNote",
                schema: "crm",
                table: "calls",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AiCostUsd",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "AiInputTokens",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "AiOutputTokens",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "AnalysisNote",
                schema: "crm",
                table: "calls");
        }
    }
}
