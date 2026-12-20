using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day18AdminApi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LowStockAt",
                schema: "crm",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 10);

            migrationBuilder.AddColumn<string>(
                name: "ShopCurrency",
                schema: "crm",
                table: "workspaces",
                type: "character varying(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "ShopLocationId",
                schema: "crm",
                table: "workspaces",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ShopLocationName",
                schema: "crm",
                table: "workspaces",
                type: "character varying(120)",
                maxLength: 120,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "ShopLocations",
                schema: "crm",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ShopName",
                schema: "crm",
                table: "workspaces",
                type: "character varying(120)",
                maxLength: 120,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "ShopSyncedAt",
                schema: "crm",
                table: "workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "InventoryUpdatedAt",
                schema: "crm",
                table: "product_variants",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CurrentQuantity",
                schema: "crm",
                table: "order_lines",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_product_variants_WorkspaceId_InventoryItemId",
                schema: "crm",
                table: "product_variants",
                columns: new[] { "WorkspaceId", "InventoryItemId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_product_variants_WorkspaceId_InventoryItemId",
                schema: "crm",
                table: "product_variants");

            migrationBuilder.DropColumn(
                name: "LowStockAt",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "ShopCurrency",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "ShopLocationId",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "ShopLocationName",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "ShopLocations",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "ShopName",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "ShopSyncedAt",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "InventoryUpdatedAt",
                schema: "crm",
                table: "product_variants");

            migrationBuilder.DropColumn(
                name: "CurrentQuantity",
                schema: "crm",
                table: "order_lines");
        }
    }
}
