using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day10Bot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "BotEnabled",
                schema: "crm",
                table: "workspaces",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "BotPricing",
                schema: "crm",
                table: "workspaces",
                type: "character varying(600)",
                maxLength: 600,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "BotPricingAr",
                schema: "crm",
                table: "workspaces",
                type: "character varying(600)",
                maxLength: 600,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "BotRegistrationUrl",
                schema: "crm",
                table: "workspaces",
                type: "character varying(300)",
                maxLength: 300,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "BotRenewalUrl",
                schema: "crm",
                table: "workspaces",
                type: "character varying(300)",
                maxLength: 300,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "BotSetUpAt",
                schema: "crm",
                table: "workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "BotAt",
                schema: "crm",
                table: "conversations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BotLanguage",
                schema: "crm",
                table: "conversations",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BotMisses",
                schema: "crm",
                table: "conversations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "BotStage",
                schema: "crm",
                table: "conversations",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BotEnabled",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "BotPricing",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "BotPricingAr",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "BotRegistrationUrl",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "BotRenewalUrl",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "BotSetUpAt",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "BotAt",
                schema: "crm",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "BotLanguage",
                schema: "crm",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "BotMisses",
                schema: "crm",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "BotStage",
                schema: "crm",
                table: "conversations");
        }
    }
}
