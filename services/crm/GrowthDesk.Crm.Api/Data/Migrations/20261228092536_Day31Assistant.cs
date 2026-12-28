using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day31Assistant : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AssistantSetUpAt",
                schema: "crm",
                table: "workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "BriefingEnabled",
                schema: "crm",
                table: "workspaces",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "BriefingHour",
                schema: "crm",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 7);

            migrationBuilder.AddColumn<int>(
                name: "ReminderMinutes",
                schema: "crm",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddColumn<bool>(
                name: "RemindersEnabled",
                schema: "crm",
                table: "workspaces",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "RemindedAt",
                schema: "crm",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReminderClaimedAt",
                schema: "crm",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReminderNote",
                schema: "crm",
                table: "bookings",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReminderTries",
                schema: "crm",
                table: "bookings",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "briefings",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    ClaimedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    By = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Opening = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Body = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    WrittenBy = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Result = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_briefings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_briefings_workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalSchema: "crm",
                        principalTable: "workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "team_events",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    StartsAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Minutes = table.Column<int>(type: "integer", nullable: false),
                    Place = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    By = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    ByMemberId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RemindedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReminderClaimedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReminderTries = table.Column<int>(type: "integer", nullable: false),
                    ReminderNote = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_team_events", x => x.Id);
                    table.ForeignKey(
                        name: "FK_team_events_workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalSchema: "crm",
                        principalTable: "workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_briefings_WorkspaceId_Day",
                schema: "crm",
                table: "briefings",
                columns: new[] { "WorkspaceId", "Day" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_team_events_WorkspaceId_StartsAt",
                schema: "crm",
                table: "team_events",
                columns: new[] { "WorkspaceId", "StartsAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "briefings",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "team_events",
                schema: "crm");

            migrationBuilder.DropColumn(
                name: "AssistantSetUpAt",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "BriefingEnabled",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "BriefingHour",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "ReminderMinutes",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "RemindersEnabled",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "RemindedAt",
                schema: "crm",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "ReminderClaimedAt",
                schema: "crm",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "ReminderNote",
                schema: "crm",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "ReminderTries",
                schema: "crm",
                table: "bookings");
        }
    }
}
