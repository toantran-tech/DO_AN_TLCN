using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WashGo.EntityFrameworkCore.EntityFrameworkCore;

namespace WashGo.EntityFrameworkCore.Migrations;

[DbContext(typeof(WashGoDbContext))]
[Migration("20261206090000_AddPublicReviewVideos")]
public class AddPublicReviewVideos : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string[]>("public_video_urls", "order_ratings",
            type: "text[]", schema: "washgo", nullable: false, defaultValueSql: "ARRAY[]::text[]");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("public_video_urls", "order_ratings", schema: "washgo");
    }
}
