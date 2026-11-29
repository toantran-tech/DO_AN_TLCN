using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WashGo.EntityFrameworkCore.EntityFrameworkCore;

namespace WashGo.EntityFrameworkCore.Migrations;

[DbContext(typeof(WashGoDbContext))]
[Migration("20261129130000_AddMerchantStorageAllocations")]
public class AddMerchantStorageAllocations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>("payment_commission_version", "orders",
            type: "integer", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<string>("quoted_storage_allocation_json", "payment_transactions",
            type: "text", schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<Guid>("cancellation_settlement_id", "payment_transactions",
            type: "uuid", schema: "washgo", nullable: true);
        migrationBuilder.Sql("""
            UPDATE washgo.payment_transactions
            SET cancellation_settlement_id = settlement_id
            WHERE settlement_id IS NOT NULL AND merchant_cancellation_share > 0
              AND cancellation_merchant_id = merchant_id_snapshot;
            """);

        migrationBuilder.CreateTable(
            name: "merchant_storage_allocations", schema: "washgo",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                payment_transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                storage_cycle_id = table.Column<Guid>(type: "uuid", nullable: false),
                merchant_id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                rate = table.Column<decimal>(type: "numeric(5,2)", nullable: false),
                commission = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                settlement_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_merchant_storage_allocations", x => x.id);
                table.ForeignKey("fk_merchant_storage_allocations_payment", x => x.payment_transaction_id,
                    principalSchema: "washgo", principalTable: "payment_transactions", principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });
        migrationBuilder.CreateIndex("IX_merchant_storage_allocations_MerchantId",
            "merchant_storage_allocations", "merchant_id", schema: "washgo");
        migrationBuilder.CreateIndex("ux_merchant_storage_allocations_payment_cycle",
            "merchant_storage_allocations", new[] { "payment_transaction_id", "storage_cycle_id" }, schema: "washgo", unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("merchant_storage_allocations", "washgo");
        migrationBuilder.DropColumn("payment_commission_version", "orders", schema: "washgo");
        migrationBuilder.DropColumn("quoted_storage_allocation_json", "payment_transactions", schema: "washgo");
        migrationBuilder.DropColumn("cancellation_settlement_id", "payment_transactions", schema: "washgo");
    }
}
