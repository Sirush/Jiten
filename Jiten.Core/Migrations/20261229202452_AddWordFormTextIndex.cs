using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jiten.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddWordFormTextIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jmdict"."IX_WordForms_Text";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 CREATE INDEX CONCURRENTLY "IX_WordForms_Text"
                                 ON "jmdict"."WordForms" ("Text") INCLUDE ("WordId", "FormType");
                                 """, suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jmdict"."IX_WordForms_Text";
                                 """, suppressTransaction: true);
        }
    }
}
