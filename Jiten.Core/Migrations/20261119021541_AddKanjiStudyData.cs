using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jiten.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddKanjiStudyData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<List<short>>(
                name: "StrokeComponents",
                schema: "jmdict",
                table: "KanjiStrokes",
                type: "smallint[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<List<string>>(
                name: "StrokeTypes",
                schema: "jmdict",
                table: "KanjiStrokes",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<int>(
                name: "ComponentOrder",
                schema: "jmdict",
                table: "Kanji",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "KanjiAnchorWords",
                schema: "jmdict",
                columns: table => new
                {
                    KanjiCharacter = table.Column<string>(type: "text", nullable: false),
                    WordId = table.Column<int>(type: "integer", nullable: false),
                    ReadingIndex = table.Column<byte>(type: "smallint", nullable: false),
                    Source = table.Column<int>(type: "integer", nullable: false),
                    Notes = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KanjiAnchorWords", x => x.KanjiCharacter);
                });

            migrationBuilder.CreateTable(
                name: "KanjiStrokeVariants",
                schema: "jmdict",
                columns: table => new
                {
                    Character = table.Column<string>(type: "text", nullable: false),
                    Variant = table.Column<string>(type: "text", nullable: false),
                    Paths = table.Column<List<string>>(type: "text[]", nullable: false),
                    StrokeTypes = table.Column<List<string>>(type: "text[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KanjiStrokeVariants", x => new { x.Character, x.Variant });
                });

            migrationBuilder.CreateIndex(
                name: "IX_KanjiAnchorWords_WordId_ReadingIndex",
                schema: "jmdict",
                table: "KanjiAnchorWords",
                columns: new[] { "WordId", "ReadingIndex" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "KanjiAnchorWords",
                schema: "jmdict");

            migrationBuilder.DropTable(
                name: "KanjiStrokeVariants",
                schema: "jmdict");

            migrationBuilder.DropColumn(
                name: "StrokeComponents",
                schema: "jmdict",
                table: "KanjiStrokes");

            migrationBuilder.DropColumn(
                name: "StrokeTypes",
                schema: "jmdict",
                table: "KanjiStrokes");

            migrationBuilder.DropColumn(
                name: "ComponentOrder",
                schema: "jmdict",
                table: "Kanji");
        }
    }
}
