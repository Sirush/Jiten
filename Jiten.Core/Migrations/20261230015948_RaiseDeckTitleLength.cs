using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jiten.Core.Migrations
{
    /// <inheritdoc />
    public partial class RaiseDeckTitleLength : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_DeckTitles_Title_Length",
                schema: "jiten",
                table: "DeckTitles");

            migrationBuilder.AlterColumn<string>(
                name: "RomajiTitle",
                schema: "jiten",
                table: "Decks",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "OriginalTitle",
                schema: "jiten",
                table: "Decks",
                type: "character varying(500)",
                maxLength: 500,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200);

            migrationBuilder.AlterColumn<string>(
                name: "EnglishTitle",
                schema: "jiten",
                table: "Decks",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200,
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_DeckTitles_Title_Length",
                schema: "jiten",
                table: "DeckTitles",
                sql: "length(\"Title\") <= 500");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_DeckTitles_Title_Length",
                schema: "jiten",
                table: "DeckTitles");

            migrationBuilder.AlterColumn<string>(
                name: "RomajiTitle",
                schema: "jiten",
                table: "Decks",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "OriginalTitle",
                schema: "jiten",
                table: "Decks",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500);

            migrationBuilder.AlterColumn<string>(
                name: "EnglishTitle",
                schema: "jiten",
                table: "Decks",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500,
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_DeckTitles_Title_Length",
                schema: "jiten",
                table: "DeckTitles",
                sql: "length(\"Title\") <= 200");
        }
    }
}
