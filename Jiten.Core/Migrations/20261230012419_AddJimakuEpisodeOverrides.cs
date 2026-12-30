using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jiten.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddJimakuEpisodeOverrides : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "EpisodeNumberManual",
                schema: "jiten",
                table: "JimakuTrackedFiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "EpisodeTitle",
                schema: "jiten",
                table: "JimakuTrackedFiles",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EpisodeNumberManual",
                schema: "jiten",
                table: "JimakuTrackedFiles");

            migrationBuilder.DropColumn(
                name: "EpisodeTitle",
                schema: "jiten",
                table: "JimakuTrackedFiles");
        }
    }
}
