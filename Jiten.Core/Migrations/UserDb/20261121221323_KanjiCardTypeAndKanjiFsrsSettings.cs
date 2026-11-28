using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jiten.Core.Migrations.UserDb
{
    /// <inheritdoc />
    public partial class KanjiCardTypeAndKanjiFsrsSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.AddColumn<int>(
                name: "KanjiReviewCount",
                schema: "user",
                table: "UserReviewDailies",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "CardType",
                schema: "user",
                table: "FsrsParameterHistories",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AlterColumn<int>(
                name: "WordId",
                schema: "user",
                table: "FsrsCards",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AddColumn<int>(
                name: "CardType",
                schema: "user",
                table: "FsrsCards",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "KanjiCharacter",
                schema: "user",
                table: "FsrsCards",
                type: "text",
                nullable: true);

            migrationBuilder.AlterColumn<int>(
                name: "WordId",
                schema: "user",
                table: "FsrsCardArchives",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AddColumn<int>(
                name: "CardType",
                schema: "user",
                table: "FsrsCardArchives",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "KanjiCharacter",
                schema: "user",
                table: "FsrsCardArchives",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "KanjiIncludeRare",
                schema: "user",
                table: "UserStudyDecks",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<short>(
                name: "KanjiOrder",
                schema: "user",
                table: "UserStudyDecks",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "KanjiRangeFrom",
                schema: "user",
                table: "UserStudyDecks",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "KanjiRangeTo",
                schema: "user",
                table: "UserStudyDecks",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "KanjiSource",
                schema: "user",
                table: "UserStudyDecks",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "KanjiSourceDeckIds",
                schema: "user",
                table: "UserStudyDecks",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "KanjiNewCardCursorStudyDeckId",
                schema: "user",
                table: "UserFsrsSettings",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "UserStudyDeckKanji",
                schema: "user",
                columns: table => new
                {
                    UserStudyDeckId = table.Column<int>(type: "integer", nullable: false),
                    KanjiCharacter = table.Column<string>(type: "text", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserStudyDeckKanji", x => new { x.UserStudyDeckId, x.KanjiCharacter });
                    table.ForeignKey(
                        name: "FK_UserStudyDeckKanji_UserStudyDecks_UserStudyDeckId",
                        column: x => x.UserStudyDeckId,
                        principalSchema: "user",
                        principalTable: "UserStudyDecks",
                        principalColumn: "UserStudyDeckId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserStudyDeckKanji_UserStudyDeckId_SortOrder",
                schema: "user",
                table: "UserStudyDeckKanji",
                columns: new[] { "UserStudyDeckId", "SortOrder" });

            migrationBuilder.CreateTable(
                name: "UserKanjiFsrsSettings",
                schema: "user",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ParametersJson = table.Column<string>(type: "jsonb", nullable: false),
                    PreviousParametersJson = table.Column<string>(type: "jsonb", nullable: true),
                    DesiredRetention = table.Column<double>(type: "double precision", nullable: true),
                    ParametersSource = table.Column<int>(type: "integer", nullable: false),
                    ParametersFittedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ParametersFittedReviewCount = table.Column<int>(type: "integer", nullable: false),
                    AutoOptimise = table.Column<bool>(type: "boolean", nullable: false),
                    AutoOptimiseAttemptedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AutoOptimiseAttemptedReviewCount = table.Column<int>(type: "integer", nullable: false),
                    AutoOptimiseLastOutcome = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserKanjiFsrsSettings", x => x.UserId);
                    table.ForeignKey(
                        name: "FK_UserKanjiFsrsSettings_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalSchema: "user",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql("""
                                 CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS "IX_FsrsCard_UserId_KanjiCharacter"
                                 ON "user"."FsrsCards" ("UserId", "KanjiCharacter")
                                 WHERE "CardType" = 1;
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS "IX_FsrsCardArchive_UserId_KanjiCharacter"
                                 ON "user"."FsrsCardArchives" ("UserId", "KanjiCharacter")
                                 WHERE "CardType" = 1;
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.Sql("""
                                 ALTER TABLE "user"."FsrsCards" ADD CONSTRAINT "CK_FsrsCard_CardKey"
                                 CHECK (("CardType" = 0 AND "WordId" IS NOT NULL AND "KanjiCharacter" IS NULL) OR ("CardType" = 1 AND "WordId" IS NULL AND "KanjiCharacter" IS NOT NULL)) NOT VALID;
                                 """);

            migrationBuilder.Sql("""
                                 ALTER TABLE "user"."FsrsCardArchives" ADD CONSTRAINT "CK_FsrsCardArchive_CardKey"
                                 CHECK (("CardType" = 0 AND "WordId" IS NOT NULL AND "KanjiCharacter" IS NULL) OR ("CardType" = 1 AND "WordId" IS NULL AND "KanjiCharacter" IS NOT NULL)) NOT VALID;
                                 """);

            migrationBuilder.Sql("""
                                 ALTER TABLE "user"."FsrsCards" VALIDATE CONSTRAINT "CK_FsrsCard_CardKey";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 ALTER TABLE "user"."FsrsCardArchives" VALIDATE CONSTRAINT "CK_FsrsCardArchive_CardKey";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""ANALYZE "user"."FsrsCards";""", suppressTransaction: true);
            migrationBuilder.Sql("""ANALYZE "user"."FsrsCardArchives";""", suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(name: "CK_FsrsCard_CardKey", schema: "user", table: "FsrsCards");

            migrationBuilder.DropCheckConstraint(name: "CK_FsrsCardArchive_CardKey", schema: "user", table: "FsrsCardArchives");

            migrationBuilder.DropTable(
                name: "UserKanjiFsrsSettings",
                schema: "user");

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "user"."IX_FsrsCard_UserId_KanjiCharacter";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "user"."IX_FsrsCardArchive_UserId_KanjiCharacter";
                                 """, suppressTransaction: true);

            migrationBuilder.DropTable(
                name: "UserStudyDeckKanji",
                schema: "user");

            migrationBuilder.DropColumn(
                name: "KanjiIncludeRare",
                schema: "user",
                table: "UserStudyDecks");

            migrationBuilder.DropColumn(
                name: "KanjiOrder",
                schema: "user",
                table: "UserStudyDecks");

            migrationBuilder.DropColumn(
                name: "KanjiRangeFrom",
                schema: "user",
                table: "UserStudyDecks");

            migrationBuilder.DropColumn(
                name: "KanjiRangeTo",
                schema: "user",
                table: "UserStudyDecks");

            migrationBuilder.DropColumn(
                name: "KanjiSource",
                schema: "user",
                table: "UserStudyDecks");

            migrationBuilder.DropColumn(
                name: "KanjiSourceDeckIds",
                schema: "user",
                table: "UserStudyDecks");

            migrationBuilder.DropColumn(
                name: "KanjiNewCardCursorStudyDeckId",
                schema: "user",
                table: "UserFsrsSettings");

            migrationBuilder.DropColumn(
                name: "KanjiReviewCount",
                schema: "user",
                table: "UserReviewDailies");

            migrationBuilder.DropColumn(
                name: "CardType",
                schema: "user",
                table: "FsrsParameterHistories");

            migrationBuilder.DropColumn(
                name: "CardType",
                schema: "user",
                table: "FsrsCards");

            migrationBuilder.DropColumn(
                name: "KanjiCharacter",
                schema: "user",
                table: "FsrsCards");

            migrationBuilder.DropColumn(
                name: "CardType",
                schema: "user",
                table: "FsrsCardArchives");

            migrationBuilder.DropColumn(
                name: "KanjiCharacter",
                schema: "user",
                table: "FsrsCardArchives");

            migrationBuilder.AlterColumn<int>(
                name: "WordId",
                schema: "user",
                table: "FsrsCards",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.AlterColumn<int>(
                name: "WordId",
                schema: "user",
                table: "FsrsCardArchives",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);
        }
    }
}
