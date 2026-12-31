using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day37ClientPacks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ClientPacksSetUpAt",
                schema: "crm",
                table: "workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "client_packs",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Client = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Answers = table.Column<string>(type: "text", nullable: false),
                    Hours = table.Column<decimal>(type: "numeric(9,2)", precision: 9, scale: 2, nullable: true),
                    HourUsd = table.Column<decimal>(type: "numeric(9,2)", precision: 9, scale: 2, nullable: true),
                    Stack = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    StackWhy = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    StackBy = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    StackAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Sample = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedBy = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_client_packs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_client_packs_workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalSchema: "crm",
                        principalTable: "workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "client_pack_ticks",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    PackId = table.Column<Guid>(type: "uuid", nullable: false),
                    Item = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    NotNeeded = table.Column<bool>(type: "boolean", nullable: false),
                    Note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    At = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    By = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_client_pack_ticks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_client_pack_ticks_client_packs_PackId",
                        column: x => x.PackId,
                        principalSchema: "crm",
                        principalTable: "client_packs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_client_pack_ticks_workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalSchema: "crm",
                        principalTable: "workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_client_pack_ticks_PackId_Item",
                schema: "crm",
                table: "client_pack_ticks",
                columns: new[] { "PackId", "Item" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_client_pack_ticks_WorkspaceId",
                schema: "crm",
                table: "client_pack_ticks",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_client_packs_WorkspaceId_UpdatedAt",
                schema: "crm",
                table: "client_packs",
                columns: new[] { "WorkspaceId", "UpdatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "client_pack_ticks",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "client_packs",
                schema: "crm");

            migrationBuilder.DropColumn(
                name: "ClientPacksSetUpAt",
                schema: "crm",
                table: "workspaces");
        }
    }
}
