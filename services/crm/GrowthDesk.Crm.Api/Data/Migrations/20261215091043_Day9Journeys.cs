using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day9Journeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "JourneysSetUpAt",
                schema: "crm",
                table: "workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReviewUrl",
                schema: "crm",
                table: "workspaces",
                type: "character varying(300)",
                maxLength: 300,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "JourneyEnrollmentId",
                schema: "crm",
                table: "outbound_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TemplateLanguage",
                schema: "crm",
                table: "outbound_messages",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TemplateName",
                schema: "crm",
                table: "outbound_messages",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TemplateParams",
                schema: "crm",
                table: "outbound_messages",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "Birthday",
                schema: "crm",
                table: "contacts",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "journeys",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Trigger = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PipelineId = table.Column<Guid>(type: "uuid", nullable: true),
                    StageId = table.Column<Guid>(type: "uuid", nullable: true),
                    TagFilter = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    StopOnReply = table.Column<bool>(type: "boolean", nullable: false),
                    StopOnStageChange = table.Column<bool>(type: "boolean", nullable: false),
                    SkipImported = table.Column<bool>(type: "boolean", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    ActiveSince = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_journeys", x => x.Id);
                    table.ForeignKey(
                        name: "FK_journeys_pipelines_PipelineId",
                        column: x => x.PipelineId,
                        principalSchema: "crm",
                        principalTable: "pipelines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_journeys_stages_StageId",
                        column: x => x.StageId,
                        principalSchema: "crm",
                        principalTable: "stages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_journeys_workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalSchema: "crm",
                        principalTable: "workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "journey_enrollments",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    JourneyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true),
                    StageIdAtStart = table.Column<Guid>(type: "uuid", nullable: true),
                    TriggerKey = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    NextStep = table.Column<int>(type: "integer", nullable: false),
                    NextAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndReason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_journey_enrollments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_journey_enrollments_contacts_ContactId",
                        column: x => x.ContactId,
                        principalSchema: "crm",
                        principalTable: "contacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_journey_enrollments_journeys_JourneyId",
                        column: x => x.JourneyId,
                        principalSchema: "crm",
                        principalTable: "journeys",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "journey_steps",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    JourneyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    DelayMinutes = table.Column<int>(type: "integer", nullable: false),
                    Action = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Body = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    WhatsAppTemplate = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    TemplateLanguage = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    TemplateParams = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_journey_steps", x => x.Id);
                    table.ForeignKey(
                        name: "FK_journey_steps_journeys_JourneyId",
                        column: x => x.JourneyId,
                        principalSchema: "crm",
                        principalTable: "journeys",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "journey_events",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    JourneyId = table.Column<Guid>(type: "uuid", nullable: false),
                    EnrollmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    Step = table.Column<int>(type: "integer", nullable: false),
                    At = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Detail = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    OutboundId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_journey_events", x => x.Id);
                    table.ForeignKey(
                        name: "FK_journey_events_journey_enrollments_EnrollmentId",
                        column: x => x.EnrollmentId,
                        principalSchema: "crm",
                        principalTable: "journey_enrollments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_outbound_messages_JourneyEnrollmentId",
                schema: "crm",
                table: "outbound_messages",
                column: "JourneyEnrollmentId");

            migrationBuilder.CreateIndex(
                name: "IX_contacts_WorkspaceId_Birthday",
                schema: "crm",
                table: "contacts",
                columns: new[] { "WorkspaceId", "Birthday" });

            migrationBuilder.CreateIndex(
                name: "IX_journey_enrollments_ContactId_Status",
                schema: "crm",
                table: "journey_enrollments",
                columns: new[] { "ContactId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_journey_enrollments_JourneyId_TriggerKey",
                schema: "crm",
                table: "journey_enrollments",
                columns: new[] { "JourneyId", "TriggerKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_journey_enrollments_Status_NextAt",
                schema: "crm",
                table: "journey_enrollments",
                columns: new[] { "Status", "NextAt" });

            migrationBuilder.CreateIndex(
                name: "IX_journey_events_EnrollmentId",
                schema: "crm",
                table: "journey_events",
                column: "EnrollmentId");

            migrationBuilder.CreateIndex(
                name: "IX_journey_events_JourneyId",
                schema: "crm",
                table: "journey_events",
                column: "JourneyId");

            migrationBuilder.CreateIndex(
                name: "IX_journey_events_WorkspaceId_At",
                schema: "crm",
                table: "journey_events",
                columns: new[] { "WorkspaceId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_journey_steps_JourneyId_Position",
                schema: "crm",
                table: "journey_steps",
                columns: new[] { "JourneyId", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_journeys_PipelineId",
                schema: "crm",
                table: "journeys",
                column: "PipelineId");

            migrationBuilder.CreateIndex(
                name: "IX_journeys_StageId",
                schema: "crm",
                table: "journeys",
                column: "StageId");

            migrationBuilder.CreateIndex(
                name: "IX_journeys_WorkspaceId_Active",
                schema: "crm",
                table: "journeys",
                columns: new[] { "WorkspaceId", "Active" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "journey_events",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "journey_steps",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "journey_enrollments",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "journeys",
                schema: "crm");

            migrationBuilder.DropIndex(
                name: "IX_outbound_messages_JourneyEnrollmentId",
                schema: "crm",
                table: "outbound_messages");

            migrationBuilder.DropIndex(
                name: "IX_contacts_WorkspaceId_Birthday",
                schema: "crm",
                table: "contacts");

            migrationBuilder.DropColumn(
                name: "JourneysSetUpAt",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "ReviewUrl",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "JourneyEnrollmentId",
                schema: "crm",
                table: "outbound_messages");

            migrationBuilder.DropColumn(
                name: "TemplateLanguage",
                schema: "crm",
                table: "outbound_messages");

            migrationBuilder.DropColumn(
                name: "TemplateName",
                schema: "crm",
                table: "outbound_messages");

            migrationBuilder.DropColumn(
                name: "TemplateParams",
                schema: "crm",
                table: "outbound_messages");

            migrationBuilder.DropColumn(
                name: "Birthday",
                schema: "crm",
                table: "contacts");
        }
    }
}
