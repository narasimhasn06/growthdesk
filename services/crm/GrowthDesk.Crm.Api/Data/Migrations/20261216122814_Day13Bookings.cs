using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day13Bookings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BookingDays",
                schema: "crm",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 62);

            migrationBuilder.AddColumn<int>(
                name: "BookingEndHour",
                schema: "crm",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 17);

            migrationBuilder.AddColumn<int>(
                name: "BookingMinutes",
                schema: "crm",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddColumn<int>(
                name: "BookingNoticeHours",
                schema: "crm",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 2);

            migrationBuilder.AddColumn<int>(
                name: "BookingStartHour",
                schema: "crm",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 9);

            migrationBuilder.AddColumn<string>(
                name: "BookingTitle",
                schema: "crm",
                table: "workspaces",
                type: "character varying(60)",
                maxLength: 60,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "VoiceAgentId",
                schema: "crm",
                table: "workspaces",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "VoiceEnabled",
                schema: "crm",
                table: "workspaces",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "VoiceSetUpAt",
                schema: "crm",
                table: "workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Agent",
                schema: "crm",
                table: "calls",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "bookings",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    StartsAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Minutes = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    By = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Notes = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ExternalId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    OutboundId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CancelledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CancelledBy = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_bookings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_bookings_contacts_ContactId",
                        column: x => x.ContactId,
                        principalSchema: "crm",
                        principalTable: "contacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_bookings_workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalSchema: "crm",
                        principalTable: "workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_workspaces_VoiceAgentId",
                schema: "crm",
                table: "workspaces",
                column: "VoiceAgentId",
                unique: true,
                filter: "\"VoiceAgentId\" <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_bookings_ContactId",
                schema: "crm",
                table: "bookings",
                column: "ContactId");

            migrationBuilder.CreateIndex(
                name: "IX_bookings_WorkspaceId_ContactId_StartsAt",
                schema: "crm",
                table: "bookings",
                columns: new[] { "WorkspaceId", "ContactId", "StartsAt" });

            migrationBuilder.CreateIndex(
                name: "IX_bookings_WorkspaceId_StartsAt",
                schema: "crm",
                table: "bookings",
                columns: new[] { "WorkspaceId", "StartsAt" },
                unique: true,
                filter: "\"Status\" = 'Booked'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bookings",
                schema: "crm");

            migrationBuilder.DropIndex(
                name: "IX_workspaces_VoiceAgentId",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "BookingDays",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "BookingEndHour",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "BookingMinutes",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "BookingNoticeHours",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "BookingStartHour",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "BookingTitle",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "VoiceAgentId",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "VoiceEnabled",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "VoiceSetUpAt",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "Agent",
                schema: "crm",
                table: "calls");
        }
    }
}
