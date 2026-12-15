using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WashGo.Domain.Entities.Policy;
using WashGo.EntityFrameworkCore.EntityFrameworkCore;

namespace WashGo.EntityFrameworkCore.Migrations;

/// <summary>
/// Approved English text per terms version. Only versions whose title and full content are exactly the approved
/// Vietnamese baseline (CRLF/LF and outer whitespace ignored) receive the approved English baseline; any other version
/// keeps no translation, so a changed policy is never shown with a translation of different text.
/// </summary>
[DbContext(typeof(WashGoDbContext))]
[Migration("20261210090000_AddTermsPolicyTranslations")]
public class AddTermsPolicyTranslations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("title_en", "terms_policies",
            type: "character varying(200)", maxLength: 200, schema: "washgo", nullable: true);
        migrationBuilder.AddColumn<string>("content_en", "terms_policies",
            type: "text", schema: "washgo", nullable: true);

        migrationBuilder.Sql($"""
            UPDATE washgo.terms_policies
            SET title_en = {Literal(TermsPolicy.DefaultTitleEn)}, content_en = {Literal(TermsPolicy.DefaultContentEn)}
            WHERE title_en IS NULL AND content_en IS NULL
              AND title = {Literal(TermsPolicy.DefaultTitle)}
              AND btrim(replace(content, E'\r\n', E'\n'), E' \t\r\n') = {Literal(TermsPolicy.DefaultContent)};
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("content_en", "terms_policies", schema: "washgo");
        migrationBuilder.DropColumn("title_en", "terms_policies", schema: "washgo");
    }

    private static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
}
