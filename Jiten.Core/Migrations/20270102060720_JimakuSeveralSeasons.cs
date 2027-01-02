using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jiten.Core.Migrations
{
    /// <inheritdoc />
    public partial class JimakuSeveralSeasons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "FilePattern",
                schema: "jiten",
                table: "JimakuSources",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500);

            migrationBuilder.AddColumn<List<int>>(
                name: "TmdbSeasons",
                schema: "jiten",
                table: "JimakuSources",
                type: "integer[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.Sql("""
                UPDATE jiten."JimakuSources" SET "TmdbSeasons" = ARRAY["TmdbSeason"] WHERE "TmdbSeason" IS NOT NULL;
                ALTER TABLE jiten."JimakuSources" ALTER COLUMN "TmdbSeasons" DROP DEFAULT;
                """);

            migrationBuilder.DropColumn(
                name: "TmdbSeason",
                schema: "jiten",
                table: "JimakuSources");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "FilePattern",
                schema: "jiten",
                table: "JimakuSources",
                type: "character varying(500)",
                maxLength: 500,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(2000)",
                oldMaxLength: 2000);

            migrationBuilder.AddColumn<int>(
                name: "TmdbSeason",
                schema: "jiten",
                table: "JimakuSources",
                type: "integer",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE jiten."JimakuSources" SET "TmdbSeason" = "TmdbSeasons"[1] WHERE cardinality("TmdbSeasons") = 1;
                """);

            migrationBuilder.DropColumn(
                name: "TmdbSeasons",
                schema: "jiten",
                table: "JimakuSources");
        }
    }
}
