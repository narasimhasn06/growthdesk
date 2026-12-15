using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day5ScoringConsent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "HotAt",
                schema: "crm",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddColumn<DateTime>(
                name: "ScoringSetUpAt",
                schema: "crm",
                table: "workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TextingEndHour",
                schema: "crm",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 20);

            migrationBuilder.AddColumn<int>(
                name: "TextingStartHour",
                schema: "crm",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 8);

            migrationBuilder.AddColumn<int>(
                name: "WarmAt",
                schema: "crm",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "Score",
                schema: "crm",
                table: "leads",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ScoreReason",
                schema: "crm",
                table: "leads",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScoreReasonBy",
                schema: "crm",
                table: "leads",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ScoredAt",
                schema: "crm",
                table: "leads",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Temperature",
                schema: "crm",
                table: "leads",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "Cool");

            migrationBuilder.AddColumn<DateTime>(
                name: "OptedOutAt",
                schema: "crm",
                table: "contacts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeZone",
                schema: "crm",
                table: "contacts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "consent_records",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Source = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Evidence = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    At = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    By = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_consent_records", x => x.Id);
                    table.ForeignKey(
                        name: "FK_consent_records_contacts_ContactId",
                        column: x => x.ContactId,
                        principalSchema: "crm",
                        principalTable: "contacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "outbound_messages",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Body = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    NotBefore = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    DoneAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outbound_messages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_outbound_messages_contacts_ContactId",
                        column: x => x.ContactId,
                        principalSchema: "crm",
                        principalTable: "contacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "scoring_rules",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Value = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Points = table.Column<int>(type: "integer", nullable: false),
                    Label = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_scoring_rules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_scoring_rules_workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalSchema: "crm",
                        principalTable: "workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_leads_WorkspaceId_Temperature",
                schema: "crm",
                table: "leads",
                columns: new[] { "WorkspaceId", "Temperature" });

            migrationBuilder.CreateIndex(
                name: "IX_consent_records_ContactId_Channel_At",
                schema: "crm",
                table: "consent_records",
                columns: new[] { "ContactId", "Channel", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_outbound_messages_ContactId_CreatedAt",
                schema: "crm",
                table: "outbound_messages",
                columns: new[] { "ContactId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_outbound_messages_Status_NotBefore",
                schema: "crm",
                table: "outbound_messages",
                columns: new[] { "Status", "NotBefore" });

            migrationBuilder.CreateIndex(
                name: "IX_scoring_rules_WorkspaceId_Position",
                schema: "crm",
                table: "scoring_rules",
                columns: new[] { "WorkspaceId", "Position" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "consent_records",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "outbound_messages",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "scoring_rules",
                schema: "crm");

            migrationBuilder.DropIndex(
                name: "IX_leads_WorkspaceId_Temperature",
                schema: "crm",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "HotAt",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "ScoringSetUpAt",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "TextingEndHour",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "TextingStartHour",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "WarmAt",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "Score",
                schema: "crm",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "ScoreReason",
                schema: "crm",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "ScoreReasonBy",
                schema: "crm",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "ScoredAt",
                schema: "crm",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "Temperature",
                schema: "crm",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "OptedOutAt",
                schema: "crm",
                table: "contacts");

            migrationBuilder.DropColumn(
                name: "TimeZone",
                schema: "crm",
                table: "contacts");
        }
    }
}
