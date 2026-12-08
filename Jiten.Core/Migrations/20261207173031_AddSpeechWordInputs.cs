using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jiten.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddSpeechWordInputs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SpeechWordInputs",
                schema: "jiten",
                columns: table => new
                {
                    Text = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Reading = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Form = table.Column<short>(type: "smallint", nullable: false),
                    Source = table.Column<short>(type: "smallint", nullable: false),
                    Revision = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpeechWordInputs", x => new { x.Text, x.Reading });
                });

            migrationBuilder.CreateIndex(
                name: "IX_SpeechWordInputs_Source_CreatedAt",
                schema: "jiten",
                table: "SpeechWordInputs",
                columns: new[] { "Source", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SpeechWordInputs",
                schema: "jiten");
        }
    }
}
