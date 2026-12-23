using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GrowthDesk.Crm.Api.Data.Migrations
{
    /// Day 23, data only: commissions still Pending were worked out before the goods-only rule, some on a basis with
    /// shipping in it. This puts each one on its order's goods (subtotal less goods refunded, never below 0) once. Paid
    /// and Void commissions are left alone, so money already paid out does not change.
    public partial class Day23PendingCommissionGoods : Migration
    {
        public const string Sql = """
            UPDATE crm.commissions AS c
            SET "Basis" = g.goods,
                "Amount" = ROUND(g.goods * c."Percent" / 100, 2),
                "UpdatedAt" = now()
            FROM (SELECT o."Id",
                         GREATEST(0, o."Subtotal" - COALESCE(o."RefundedGoods", LEAST(o."Refunded", o."Subtotal"))) AS goods
                  FROM crm.orders AS o) AS g
            WHERE c."OrderId" = g."Id" AND c."Status" = 'Pending' AND c."Basis" <> g.goods;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Sql);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: the old bases are not kept, and the goods basis is the right one.
        }
    }
}
