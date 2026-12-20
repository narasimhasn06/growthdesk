using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Day19Lots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "lots",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    VariantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Supplier = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    SupplierRef = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    ReceivedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    BestBefore = table.Column<DateOnly>(type: "date", nullable: true),
                    Received = table.Column<int>(type: "integer", nullable: false),
                    Allocated = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RecalledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RecallReason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    RecalledBy = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    Notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Sample = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_lots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_lots_workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalSchema: "crm",
                        principalTable: "workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "lot_allocations",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    LotId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderLineId = table.Column<Guid>(type: "uuid", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    AllocatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_lot_allocations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_lot_allocations_lots_LotId",
                        column: x => x.LotId,
                        principalSchema: "crm",
                        principalTable: "lots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_lot_allocations_orders_OrderId",
                        column: x => x.OrderId,
                        principalSchema: "crm",
                        principalTable: "orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "recall_notices",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    LotId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OutboundId = table.Column<Guid>(type: "uuid", nullable: true),
                    Verdict = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    At = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    By = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_recall_notices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_recall_notices_contacts_ContactId",
                        column: x => x.ContactId,
                        principalSchema: "crm",
                        principalTable: "contacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_recall_notices_lots_LotId",
                        column: x => x.LotId,
                        principalSchema: "crm",
                        principalTable: "lots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_lot_allocations_LotId",
                schema: "crm",
                table: "lot_allocations",
                column: "LotId");

            migrationBuilder.CreateIndex(
                name: "IX_lot_allocations_OrderId",
                schema: "crm",
                table: "lot_allocations",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_lot_allocations_OrderLineId_LotId",
                schema: "crm",
                table: "lot_allocations",
                columns: new[] { "OrderLineId", "LotId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_lots_WorkspaceId_Code",
                schema: "crm",
                table: "lots",
                columns: new[] { "WorkspaceId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_lots_WorkspaceId_VariantId_Status",
                schema: "crm",
                table: "lots",
                columns: new[] { "WorkspaceId", "VariantId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_recall_notices_ContactId",
                schema: "crm",
                table: "recall_notices",
                column: "ContactId");

            migrationBuilder.CreateIndex(
                name: "IX_recall_notices_LotId_ContactId_Channel",
                schema: "crm",
                table: "recall_notices",
                columns: new[] { "LotId", "ContactId", "Channel" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "lot_allocations",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "recall_notices",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "lots",
                schema: "crm");
        }
    }
}
