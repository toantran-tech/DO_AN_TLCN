using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WashGo.EntityFrameworkCore.EntityFrameworkCore;

namespace WashGo.EntityFrameworkCore.Migrations;

[DbContext(typeof(WashGoDbContext))]
[Migration("20261129120000_AddOrderCommissionFinancialSnapshots")]
public class AddOrderCommissionFinancialSnapshots : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "merchant_cancellation_offsets", schema: "washgo",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                order_id = table.Column<Guid>(type: "uuid", nullable: false),
                merchant_id = table.Column<Guid>(type: "uuid", nullable: false),
                recorded_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                commission = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                points = table.Column<long>(type: "bigint", nullable: false),
                is_fee_income = table.Column<bool>(type: "boolean", nullable: false),
                settlement_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_merchant_cancellation_offsets", x => x.id));
        migrationBuilder.CreateIndex("IX_merchant_cancellation_offsets_OrderId_IsFeeIncome",
            "merchant_cancellation_offsets", new[] { "order_id", "is_fee_income" }, schema: "washgo", unique: true);
        migrationBuilder.CreateIndex("IX_merchant_cancellation_offsets_MerchantId_RecordedAt",
            "merchant_cancellation_offsets", new[] { "merchant_id", "recorded_at" }, schema: "washgo");
        migrationBuilder.AddColumn<Guid>("actuals_merchant_id", "orders", type: "uuid", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<decimal>("actuals_merchant_commission_rate", "orders", type: "numeric(18,2)", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<decimal>("payment_commission_base", "orders", type: "numeric(18,2)", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<decimal>("payment_commission_storage_base", "orders", type: "numeric(18,2)", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<decimal>("payment_commission_rate", "orders", type: "numeric(18,2)", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<Guid>("payment_commission_merchant_id", "orders", type: "uuid", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<DateTime>("payment_commission_locked_at", "orders", type: "timestamp with time zone", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<Guid>("cancellation_fee_merchant_id", "orders", type: "uuid", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<decimal>("cancellation_fee_commission_rate", "orders", type: "numeric(18,2)", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<string>("cancellation_fee_eligibility", "orders", type: "text", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<decimal>("quoted_commission_base", "payment_transactions", type: "numeric(18,2)", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<decimal>("quoted_storage_commission_base", "payment_transactions", type: "numeric(18,2)", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<decimal>("merchant_commission", "payment_transactions", type: "numeric(18,2)", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<decimal>("platform_fee_commission", "payment_transactions", type: "numeric(18,2)", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<decimal>("merchant_cancellation_share", "payment_transactions", type: "numeric(18,2)", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<Guid>("cancellation_merchant_id", "payment_transactions", type: "uuid", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<decimal>("merchant_commission_reversed", "refund_requests", type: "numeric(18,2)", schema: "washgo", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("merchant_cancellation_offsets", "washgo");
        migrationBuilder.DropColumn("actuals_merchant_id", "orders", schema: "washgo");
        migrationBuilder.DropColumn("actuals_merchant_commission_rate", "orders", schema: "washgo");
        migrationBuilder.DropColumn("payment_commission_base", "orders", schema: "washgo");
        migrationBuilder.DropColumn("payment_commission_storage_base", "orders", schema: "washgo");
        migrationBuilder.DropColumn("payment_commission_rate", "orders", schema: "washgo");
        migrationBuilder.DropColumn("payment_commission_merchant_id", "orders", schema: "washgo");
        migrationBuilder.DropColumn("payment_commission_locked_at", "orders", schema: "washgo");
        migrationBuilder.DropColumn("cancellation_fee_merchant_id", "orders", schema: "washgo");
        migrationBuilder.DropColumn("cancellation_fee_commission_rate", "orders", schema: "washgo");
        migrationBuilder.DropColumn("cancellation_fee_eligibility", "orders", schema: "washgo");
        migrationBuilder.DropColumn("quoted_commission_base", "payment_transactions", schema: "washgo");
        migrationBuilder.DropColumn("quoted_storage_commission_base", "payment_transactions", schema: "washgo");
        migrationBuilder.DropColumn("merchant_commission", "payment_transactions", schema: "washgo");
        migrationBuilder.DropColumn("platform_fee_commission", "payment_transactions", schema: "washgo");
        migrationBuilder.DropColumn("merchant_cancellation_share", "payment_transactions", schema: "washgo");
        migrationBuilder.DropColumn("cancellation_merchant_id", "payment_transactions", schema: "washgo");
        migrationBuilder.DropColumn("merchant_commission_reversed", "refund_requests", schema: "washgo");
    }
}
