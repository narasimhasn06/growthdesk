using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day11Texter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TexterAreaQuestion",
                schema: "crm",
                table: "workspaces",
                type: "character varying(160)",
                maxLength: 160,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "TexterBudgetQuestion",
                schema: "crm",
                table: "workspaces",
                type: "character varying(160)",
                maxLength: 160,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "TexterEnabled",
                schema: "crm",
                table: "workspaces",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "TexterSetUpAt",
                schema: "crm",
                table: "workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TexterTimeframeQuestion",
                schema: "crm",
                table: "workspaces",
                type: "character varying(160)",
                maxLength: 160,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Area",
                schema: "crm",
                table: "leads",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Budget",
                schema: "crm",
                table: "leads",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Qualify",
                schema: "crm",
                table: "leads",
                type: "character varying(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QualifyAsking",
                schema: "crm",
                table: "leads",
                type: "character varying(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "QualifyAt",
                schema: "crm",
                table: "leads",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "QualifyMisses",
                schema: "crm",
                table: "leads",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "QualifyReason",
                schema: "crm",
                table: "leads",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Timeframe",
                schema: "crm",
                table: "leads",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TexterAreaQuestion",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "TexterBudgetQuestion",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "TexterEnabled",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "TexterSetUpAt",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "TexterTimeframeQuestion",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "Area",
                schema: "crm",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "Budget",
                schema: "crm",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "Qualify",
                schema: "crm",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "QualifyAsking",
                schema: "crm",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "QualifyAt",
                schema: "crm",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "QualifyMisses",
                schema: "crm",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "QualifyReason",
                schema: "crm",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "Timeframe",
                schema: "crm",
                table: "leads");
        }
    }
}
