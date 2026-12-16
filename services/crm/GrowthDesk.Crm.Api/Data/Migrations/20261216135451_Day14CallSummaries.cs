using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day14CallSummaries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CallListEnabled",
                schema: "crm",
                table: "workspaces",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "CallListHour",
                schema: "crm",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 8);

            migrationBuilder.AddColumn<DateOnly>(
                name: "CallListSentOn",
                schema: "crm",
                table: "workspaces",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CallListSetUpAt",
                schema: "crm",
                table: "workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "ForMessageId",
                schema: "crm",
                table: "reply_drafts",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "CallId",
                schema: "crm",
                table: "reply_drafts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Subject",
                schema: "crm",
                table: "reply_drafts",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "ContactId",
                schema: "crm",
                table: "calls",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<List<string>>(
                name: "Actions",
                schema: "crm",
                table: "calls",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");   // calls filed before Day 14 have no action items

            migrationBuilder.AddColumn<DateTime>(
                name: "AnalysedAt",
                schema: "crm",
                table: "calls",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AnalysedBy",
                schema: "crm",
                table: "calls",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CallerName",
                schema: "crm",
                table: "calls",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DraftId",
                schema: "crm",
                table: "calls",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "FollowUp",
                schema: "crm",
                table: "calls",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "FollowedUpAt",
                schema: "crm",
                table: "calls",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FollowedUpBy",
                schema: "crm",
                table: "calls",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Intent",
                schema: "crm",
                table: "calls",
                type: "character varying(160)",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Interest",
                schema: "crm",
                table: "calls",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Result",
                schema: "crm",
                table: "calls",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Summary",
                schema: "crm",
                table: "calls",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Timeframe",
                schema: "crm",
                table: "calls",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Title",
                schema: "crm",
                table: "calls",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Transcript",
                schema: "crm",
                table: "calls",
                type: "character varying(16000)",
                maxLength: 16000,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_calls_WorkspaceId_FollowUp_FollowedUpAt",
                schema: "crm",
                table: "calls",
                columns: new[] { "WorkspaceId", "FollowUp", "FollowedUpAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_calls_WorkspaceId_FollowUp_FollowedUpAt",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "CallListEnabled",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "CallListHour",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "CallListSentOn",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "CallListSetUpAt",
                schema: "crm",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "CallId",
                schema: "crm",
                table: "reply_drafts");

            migrationBuilder.DropColumn(
                name: "Subject",
                schema: "crm",
                table: "reply_drafts");

            migrationBuilder.DropColumn(
                name: "Actions",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "AnalysedAt",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "AnalysedBy",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "CallerName",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "DraftId",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "FollowUp",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "FollowedUpAt",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "FollowedUpBy",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "Intent",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "Interest",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "Result",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "Summary",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "Timeframe",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "Title",
                schema: "crm",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "Transcript",
                schema: "crm",
                table: "calls");

            migrationBuilder.AlterColumn<Guid>(
                name: "ForMessageId",
                schema: "crm",
                table: "reply_drafts",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "ContactId",
                schema: "crm",
                table: "calls",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
