using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jiten.Core.Migrations
{
    /// <inheritdoc />
    public partial class MergeDeckWordsDeckIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET maintenance_work_mem = '1GB';", suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_DeckWords_DeckId_WordId_ReadingIndex_IncOcc";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 CREATE UNIQUE INDEX CONCURRENTLY "IX_DeckWords_DeckId_WordId_ReadingIndex_IncOcc"
                                 ON "jiten"."DeckWords" ("DeckId", "WordId", "ReadingIndex")
                                 INCLUDE ("Occurrences");
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_DeckWords_DeckId_IncWordIdReadingIndexOcc";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_DeckWords_DeckId_WordId_ReadingIndex";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_ExampleSentence_DeckId";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 CREATE INDEX CONCURRENTLY "IX_ExampleSentence_DeckId"
                                 ON "jiten"."ExampleSentences" ("DeckId");
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_ExampleSentence_DeckId_Difficulty";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_DeckRawText_DeckId";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jmdict"."IX_WordForms_WordId";
                                 """, suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET maintenance_work_mem = '1GB';", suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_DeckWords_DeckId_WordId_ReadingIndex";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 CREATE UNIQUE INDEX CONCURRENTLY "IX_DeckWords_DeckId_WordId_ReadingIndex"
                                 ON "jiten"."DeckWords" ("DeckId", "WordId", "ReadingIndex");
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_DeckWords_DeckId_IncWordIdReadingIndexOcc";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 CREATE INDEX CONCURRENTLY "IX_DeckWords_DeckId_IncWordIdReadingIndexOcc"
                                 ON "jiten"."DeckWords" ("DeckId")
                                 INCLUDE ("WordId", "ReadingIndex", "Occurrences");
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_DeckWords_DeckId_WordId_ReadingIndex_IncOcc";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_ExampleSentence_DeckId_Difficulty";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 CREATE INDEX CONCURRENTLY "IX_ExampleSentence_DeckId_Difficulty"
                                 ON "jiten"."ExampleSentences" ("DeckId", "Difficulty");
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_ExampleSentence_DeckId";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jiten"."IX_DeckRawText_DeckId";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 CREATE INDEX CONCURRENTLY "IX_DeckRawText_DeckId"
                                 ON "jiten"."DeckRawTexts" ("DeckId");
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "jmdict"."IX_WordForms_WordId";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 CREATE INDEX CONCURRENTLY "IX_WordForms_WordId"
                                 ON "jmdict"."WordForms" ("WordId");
                                 """, suppressTransaction: true);
        }
    }
}
