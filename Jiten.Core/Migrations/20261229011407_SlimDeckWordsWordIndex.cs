using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jiten.Core.Migrations
{
    /// <inheritdoc />
    public partial class SlimDeckWordsWordIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET maintenance_work_mem = '1GB';", suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_DeckWords_WordId_ReadingIndex";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 CREATE INDEX CONCURRENTLY "IX_DeckWords_WordId_ReadingIndex"
                                 ON "jiten"."DeckWords" ("WordId", "ReadingIndex");
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_DeckWords_WordId_ReadingIndex_IncDeckIdOcc";
                                 """, suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET maintenance_work_mem = '1GB';", suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_DeckWords_WordId_ReadingIndex_IncDeckIdOcc";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 CREATE INDEX CONCURRENTLY "IX_DeckWords_WordId_ReadingIndex_IncDeckIdOcc"
                                 ON "jiten"."DeckWords" ("WordId", "ReadingIndex")
                                 INCLUDE ("DeckId", "Occurrences");
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_DeckWords_WordId_ReadingIndex";
                                 """, suppressTransaction: true);
        }
    }
}
