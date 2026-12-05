using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Jiten.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddSpeechVoicesAndClips : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SpeechClips",
                schema: "jiten",
                columns: table => new
                {
                    VoiceId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Kind = table.Column<short>(type: "smallint", nullable: false),
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RecipeVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    WorkerId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ByteSize = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpeechClips", x => new { x.VoiceId, x.Kind, x.Hash });
                });

            migrationBuilder.CreateTable(
                name: "SpeechVoices",
                schema: "jiten",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Label = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SupportsWords = table.Column<bool>(type: "boolean", nullable: false),
                    SupportsSentences = table.Column<bool>(type: "boolean", nullable: false),
                    Tier = table.Column<short>(type: "smallint", nullable: false),
                    Gender = table.Column<short>(type: "smallint", nullable: false),
                    LegacyFallbackVoice = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpeechVoices", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SpeechClips_WorkerId",
                schema: "jiten",
                table: "SpeechClips",
                column: "WorkerId");

            migrationBuilder.CreateTable(
                name: "SpeechClipReports",
                schema: "jiten",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    VoiceId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Kind = table.Column<short>(type: "smallint", nullable: false),
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UserId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Text = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    PayloadJson = table.Column<string>(type: "text", nullable: false),
                    Take = table.Column<int>(type: "integer", nullable: false),
                    BeforePath = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReviewedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpeechClipReports", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SpeechClipReports_Clip",
                schema: "jiten",
                table: "SpeechClipReports",
                columns: new[] { "VoiceId", "Kind", "Hash" });

            migrationBuilder.CreateIndex(
                name: "IX_SpeechClipReports_Queue",
                schema: "jiten",
                table: "SpeechClipReports",
                columns: new[] { "ReviewedAt", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SpeechClipReports_Reporter",
                schema: "jiten",
                table: "SpeechClipReports",
                columns: new[] { "UserId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SpeechClips",
                schema: "jiten");

            migrationBuilder.DropTable(
                name: "SpeechVoices",
                schema: "jiten");

            migrationBuilder.DropTable(
                name: "SpeechClipReports",
                schema: "jiten");
        }
    }
}
