using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day4Intake : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_contacts_WorkspaceId_Email",
                schema: "crm",
                table: "contacts");

            migrationBuilder.AddColumn<string>(
                name: "DefaultCountry",
                schema: "crm",
                table: "workspaces",
                type: "character varying(2)",
                maxLength: 2,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "RoutingMode",
                schema: "crm",
                table: "workspaces",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Manual");

            migrationBuilder.AddColumn<DateTime>(
                name: "LastLeadAssignedAt",
                schema: "crm",
                table: "workspace_members",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Notes",
                schema: "crm",
                table: "leads",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "intake_events",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: true),
                    Channel = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ExternalId = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    ReceivedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: true),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true),
                    AssignedMemberId = table.Column<Guid>(type: "uuid", nullable: true),
                    Summary = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_intake_events", x => x.Id);
                    table.ForeignKey(
                        name: "FK_intake_events_workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalSchema: "crm",
                        principalTable: "workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "intake_sources",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    KeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    KeyPrefix = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    PipelineId = table.Column<Guid>(type: "uuid", nullable: true),
                    Tags = table.Column<List<string>>(type: "text[]", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastReceivedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReceivedCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_intake_sources", x => x.Id);
                    table.ForeignKey(
                        name: "FK_intake_sources_pipelines_PipelineId",
                        column: x => x.PipelineId,
                        principalSchema: "crm",
                        principalTable: "pipelines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_intake_sources_workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalSchema: "crm",
                        principalTable: "workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_contacts_WorkspaceId_Email",
                schema: "crm",
                table: "contacts",
                columns: new[] { "WorkspaceId", "Email" },
                unique: true,
                filter: "\"Email\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_intake_events_WorkspaceId_ReceivedAt",
                schema: "crm",
                table: "intake_events",
                columns: new[] { "WorkspaceId", "ReceivedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_intake_events_WorkspaceId_SourceId_ExternalId",
                schema: "crm",
                table: "intake_events",
                columns: new[] { "WorkspaceId", "SourceId", "ExternalId" },
                unique: true,
                filter: "\"ExternalId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_intake_sources_KeyHash",
                schema: "crm",
                table: "intake_sources",
                column: "KeyHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_intake_sources_PipelineId",
                schema: "crm",
                table: "intake_sources",
                column: "PipelineId");

            migrationBuilder.CreateIndex(
                name: "IX_intake_sources_WorkspaceId",
                schema: "crm",
                table: "intake_sources",
                column: "WorkspaceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "intake_events",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "intake_sources",
                schema: "crm");

            migrationBuilder.DropIndex(
                name: "IX_contacts_WorkspaceId_Email",
                schema: "crm",
                table: "contacts");

            migrationBuilder.DropColumn(
                name: "DefaultCountry",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "RoutingMode",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "LastLeadAssignedAt",
                schema: "crm",
                table: "workspace_members");

            migrationBuilder.DropColumn(
                name: "Notes",
                schema: "crm",
                table: "leads");

            migrationBuilder.CreateIndex(
                name: "IX_contacts_WorkspaceId_Email",
                schema: "crm",
                table: "contacts",
                columns: new[] { "WorkspaceId", "Email" });
        }
    }
}
