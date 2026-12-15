using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day6Inbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "InboxSetUpAt",
                schema: "crm",
                table: "workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "Body",
                schema: "crm",
                table: "outbound_messages",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(1000)",
                oldMaxLength: 1000);

            migrationBuilder.AddColumn<string>(
                name: "ExternalId",
                schema: "crm",
                table: "outbound_messages",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "InboxMessageId",
                schema: "crm",
                table: "outbound_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Subject",
                schema: "crm",
                table: "outbound_messages",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TelegramChatId",
                schema: "crm",
                table: "contacts",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "conversations",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    AssignedMemberId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastMessageAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastPreview = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    LastDirection = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    LastChannel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    LastInboundAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Unread = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_conversations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_conversations_contacts_ContactId",
                        column: x => x.ContactId,
                        principalSchema: "crm",
                        principalTable: "contacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_conversations_workspace_members_AssignedMemberId",
                        column: x => x.AssignedMemberId,
                        principalSchema: "crm",
                        principalTable: "workspace_members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "inbox_channels",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Address = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Label = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inbox_channels", x => x.Id);
                    table.ForeignKey(
                        name: "FK_inbox_channels_workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalSchema: "crm",
                        principalTable: "workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "inbox_messages",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    Direction = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    Channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Body = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    Status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Detail = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ExternalId = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    OutboundId = table.Column<Guid>(type: "uuid", nullable: true),
                    At = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StatusAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    By = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inbox_messages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_inbox_messages_conversations_ConversationId",
                        column: x => x.ConversationId,
                        principalSchema: "crm",
                        principalTable: "conversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "chat_sessions",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: true),
                    VisitorName = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    VisitorEmail = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chat_sessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_chat_sessions_contacts_ContactId",
                        column: x => x.ContactId,
                        principalSchema: "crm",
                        principalTable: "contacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_chat_sessions_inbox_channels_ChannelId",
                        column: x => x.ChannelId,
                        principalSchema: "crm",
                        principalTable: "inbox_channels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_contacts_WorkspaceId_TelegramChatId",
                schema: "crm",
                table: "contacts",
                columns: new[] { "WorkspaceId", "TelegramChatId" });

            migrationBuilder.CreateIndex(
                name: "IX_chat_sessions_ChannelId",
                schema: "crm",
                table: "chat_sessions",
                column: "ChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_chat_sessions_ContactId",
                schema: "crm",
                table: "chat_sessions",
                column: "ContactId");

            migrationBuilder.CreateIndex(
                name: "IX_chat_sessions_TokenHash",
                schema: "crm",
                table: "chat_sessions",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_conversations_AssignedMemberId",
                schema: "crm",
                table: "conversations",
                column: "AssignedMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_conversations_ContactId",
                schema: "crm",
                table: "conversations",
                column: "ContactId");

            migrationBuilder.CreateIndex(
                name: "IX_conversations_WorkspaceId_ContactId",
                schema: "crm",
                table: "conversations",
                columns: new[] { "WorkspaceId", "ContactId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_conversations_WorkspaceId_Status_LastMessageAt",
                schema: "crm",
                table: "conversations",
                columns: new[] { "WorkspaceId", "Status", "LastMessageAt" });

            migrationBuilder.CreateIndex(
                name: "IX_inbox_channels_Channel_Address",
                schema: "crm",
                table: "inbox_channels",
                columns: new[] { "Channel", "Address" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_inbox_channels_WorkspaceId",
                schema: "crm",
                table: "inbox_channels",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_inbox_messages_ContactId_Channel_Direction_At",
                schema: "crm",
                table: "inbox_messages",
                columns: new[] { "ContactId", "Channel", "Direction", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_inbox_messages_ConversationId_At",
                schema: "crm",
                table: "inbox_messages",
                columns: new[] { "ConversationId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_inbox_messages_WorkspaceId_Channel_ExternalId",
                schema: "crm",
                table: "inbox_messages",
                columns: new[] { "WorkspaceId", "Channel", "ExternalId" },
                unique: true,
                filter: "\"ExternalId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "chat_sessions",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "inbox_messages",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "inbox_channels",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "conversations",
                schema: "crm");

            migrationBuilder.DropIndex(
                name: "IX_contacts_WorkspaceId_TelegramChatId",
                schema: "crm",
                table: "contacts");

            migrationBuilder.DropColumn(
                name: "InboxSetUpAt",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "ExternalId",
                schema: "crm",
                table: "outbound_messages");

            migrationBuilder.DropColumn(
                name: "InboxMessageId",
                schema: "crm",
                table: "outbound_messages");

            migrationBuilder.DropColumn(
                name: "Subject",
                schema: "crm",
                table: "outbound_messages");

            migrationBuilder.DropColumn(
                name: "TelegramChatId",
                schema: "crm",
                table: "contacts");

            migrationBuilder.AlterColumn<string>(
                name: "Body",
                schema: "crm",
                table: "outbound_messages",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(4000)",
                oldMaxLength: 4000);
        }
    }
}
