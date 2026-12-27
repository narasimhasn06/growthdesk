using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GrowthDesk.Gateway.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day30Connections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "mcp_connections",
                schema: "identity",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    Workspace = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    CanWrite = table.Column<bool>(type: "boolean", nullable: false),
                    ClientId = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ClientName = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastUsedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RevokedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mcp_connections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "mcp_tokens",
                schema: "identity",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RedirectUri = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CodeChallenge = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UsedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mcp_tokens", x => x.Id);
                    table.ForeignKey(
                        name: "FK_mcp_tokens_mcp_connections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalSchema: "identity",
                        principalTable: "mcp_connections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_mcp_connections_UserId",
                schema: "identity",
                table: "mcp_connections",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_mcp_tokens_ConnectionId",
                schema: "identity",
                table: "mcp_tokens",
                column: "ConnectionId");

            migrationBuilder.CreateIndex(
                name: "IX_mcp_tokens_TokenHash",
                schema: "identity",
                table: "mcp_tokens",
                column: "TokenHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "mcp_tokens",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "mcp_connections",
                schema: "identity");
        }
    }
}
