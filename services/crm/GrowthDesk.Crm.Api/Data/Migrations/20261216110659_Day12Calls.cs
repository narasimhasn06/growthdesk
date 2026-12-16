using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day12Calls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "MissedCallEnabled",
                schema: "crm",
                table: "workspaces",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "MissedCallForwardTo",
                schema: "crm",
                table: "workspaces",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "MissedCallSetUpAt",
                schema: "crm",
                table: "workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MissedCallText",
                schema: "crm",
                table: "workspaces",
                type: "character varying(320)",
                maxLength: 320,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "calls",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExternalId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    From = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    To = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Reason = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    DurationSeconds = table.Column<int>(type: "integer", nullable: true),
                    At = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    TextBack = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    OutboundId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_calls", x => x.Id);
                    table.ForeignKey(
                        name: "FK_calls_contacts_ContactId",
                        column: x => x.ContactId,
                        principalSchema: "crm",
                        principalTable: "contacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_calls_workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalSchema: "crm",
                        principalTable: "workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_calls_ContactId",
                schema: "crm",
                table: "calls",
                column: "ContactId");

            migrationBuilder.CreateIndex(
                name: "IX_calls_ExternalId",
                schema: "crm",
                table: "calls",
                column: "ExternalId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_calls_WorkspaceId_At",
                schema: "crm",
                table: "calls",
                columns: new[] { "WorkspaceId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_calls_WorkspaceId_ContactId_At",
                schema: "crm",
                table: "calls",
                columns: new[] { "WorkspaceId", "ContactId", "At" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "calls",
                schema: "crm");

            migrationBuilder.DropColumn(
                name: "MissedCallEnabled",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "MissedCallForwardTo",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "MissedCallSetUpAt",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "MissedCallText",
                schema: "crm",
                table: "workspaces");
        }
    }
}
