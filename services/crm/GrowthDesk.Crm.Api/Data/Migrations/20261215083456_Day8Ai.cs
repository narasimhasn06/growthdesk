using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day8Ai : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AiSetUpAt",
                schema: "crm",
                table: "workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AiSuggestReplies",
                schema: "crm",
                table: "workspaces",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "AiTone",
                schema: "crm",
                table: "workspaces",
                type: "character varying(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "AiAt",
                schema: "crm",
                table: "inbox_messages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiBy",
                schema: "crm",
                table: "inbox_messages",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiCategory",
                schema: "crm",
                table: "inbox_messages",
                type: "character varying(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiMood",
                schema: "crm",
                table: "inbox_messages",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiUrgency",
                schema: "crm",
                table: "inbox_messages",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AiAt",
                schema: "crm",
                table: "conversations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiBy",
                schema: "crm",
                table: "conversations",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiCategory",
                schema: "crm",
                table: "conversations",
                type: "character varying(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiMood",
                schema: "crm",
                table: "conversations",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiUrgency",
                schema: "crm",
                table: "conversations",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HumanReason",
                schema: "crm",
                table: "conversations",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "NeedsHuman",
                schema: "crm",
                table: "conversations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Summary",
                schema: "crm",
                table: "conversations",
                type: "character varying(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SummaryAt",
                schema: "crm",
                table: "conversations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ai_eval_runs",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    By = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Engine = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Cases = table.Column<int>(type: "integer", nullable: false),
                    CategoryHits = table.Column<int>(type: "integer", nullable: false),
                    UrgencyHits = table.Column<int>(type: "integer", nullable: false),
                    MoodHits = table.Column<int>(type: "integer", nullable: false),
                    HumanHits = table.Column<int>(type: "integer", nullable: false),
                    UnsafeDrafts = table.Column<int>(type: "integer", nullable: false),
                    Score = table.Column<int>(type: "integer", nullable: false),
                    Details = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_eval_runs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "reply_drafts",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    ForMessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Body = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    Status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Model = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReviewedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    ReviewedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SentMessageId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reply_drafts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_reply_drafts_conversations_ConversationId",
                        column: x => x.ConversationId,
                        principalSchema: "crm",
                        principalTable: "conversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ai_eval_runs_WorkspaceId_At",
                schema: "crm",
                table: "ai_eval_runs",
                columns: new[] { "WorkspaceId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_reply_drafts_ConversationId_Status",
                schema: "crm",
                table: "reply_drafts",
                columns: new[] { "ConversationId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_reply_drafts_WorkspaceId_Status_CreatedAt",
                schema: "crm",
                table: "reply_drafts",
                columns: new[] { "WorkspaceId", "Status", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_eval_runs",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "reply_drafts",
                schema: "crm");

            migrationBuilder.DropColumn(
                name: "AiSetUpAt",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "AiSuggestReplies",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "AiTone",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "AiAt",
                schema: "crm",
                table: "inbox_messages");

            migrationBuilder.DropColumn(
                name: "AiBy",
                schema: "crm",
                table: "inbox_messages");

            migrationBuilder.DropColumn(
                name: "AiCategory",
                schema: "crm",
                table: "inbox_messages");

            migrationBuilder.DropColumn(
                name: "AiMood",
                schema: "crm",
                table: "inbox_messages");

            migrationBuilder.DropColumn(
                name: "AiUrgency",
                schema: "crm",
                table: "inbox_messages");

            migrationBuilder.DropColumn(
                name: "AiAt",
                schema: "crm",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "AiBy",
                schema: "crm",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "AiCategory",
                schema: "crm",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "AiMood",
                schema: "crm",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "AiUrgency",
                schema: "crm",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "HumanReason",
                schema: "crm",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "NeedsHuman",
                schema: "crm",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "Summary",
                schema: "crm",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "SummaryAt",
                schema: "crm",
                table: "conversations");
        }
    }
}
