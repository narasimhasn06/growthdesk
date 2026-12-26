using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day27Checker : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Check",
                schema: "crm",
                table: "reply_drafts",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CheckNote",
                schema: "crm",
                table: "reply_drafts",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CheckedBy",
                schema: "crm",
                table: "reply_drafts",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "Check", schema: "crm", table: "reply_drafts");
            migrationBuilder.DropColumn(name: "CheckNote", schema: "crm", table: "reply_drafts");
            migrationBuilder.DropColumn(name: "CheckedBy", schema: "crm", table: "reply_drafts");
        }
    }
}
