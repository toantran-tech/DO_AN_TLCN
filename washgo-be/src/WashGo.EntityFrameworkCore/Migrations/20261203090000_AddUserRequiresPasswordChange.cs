using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WashGo.EntityFrameworkCore.EntityFrameworkCore;

namespace WashGo.EntityFrameworkCore.Migrations;

/// <summary>
/// Durable "must replace the issued temporary password" flag for Merchant/Shipper accounts.
/// Existing accounts are not backfilled: only accounts created after this release receive the flag.
/// </summary>
[DbContext(typeof(WashGoDbContext))]
[Migration("20261203090000_AddUserRequiresPasswordChange")]
public class AddUserRequiresPasswordChange : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>("requires_password_change", "users",
            type: "boolean", schema: "washgo", nullable: false, defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("requires_password_change", "users", schema: "washgo");
    }
}
