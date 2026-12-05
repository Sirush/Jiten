using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Jiten.Core.Migrations.UserDb
{
    /// <inheritdoc />
    public partial class AddUserTranscriptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UserTranscriptions",
                schema: "user",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Source = table.Column<int>(type: "integer", nullable: false),
                    ExternalId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Channel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Terms = table.Column<string>(type: "text", nullable: true),
                    Method = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    DeclaredSeconds = table.Column<double>(type: "double precision", nullable: false),
                    AudioSeconds = table.Column<double>(type: "double precision", nullable: false),
                    TotalBytes = table.Column<long>(type: "bigint", nullable: false),
                    ReceivedBytes = table.Column<long>(type: "bigint", nullable: false),
                    PartCount = table.Column<int>(type: "integer", nullable: false),
                    Complete = table.Column<bool>(type: "boolean", nullable: false),
                    JobId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    JobSequence = table.Column<int>(type: "integer", nullable: false),
                    JobQueuedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StableUntil = table.Column<double>(type: "double precision", nullable: true),
                    StableStreamId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    LastSegmentSequence = table.Column<int>(type: "integer", nullable: false),
                    Lines = table.Column<string>(type: "text", nullable: false),
                    LineCount = table.Column<int>(type: "integer", nullable: false),
                    NextLineId = table.Column<int>(type: "integer", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Changes = table.Column<string>(type: "text", nullable: false),
                    CoveredRanges = table.Column<string>(type: "text", nullable: false),
                    FailureReason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastUploadAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    QueuedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserTranscriptions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UserTranscriptions_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalSchema: "user",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UserTranscriptionUsages",
                schema: "user",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Hour = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Channel = table.Column<int>(type: "integer", nullable: false),
                    AudioSeconds = table.Column<double>(type: "double precision", nullable: false),
                    Transcriptions = table.Column<int>(type: "integer", nullable: false),
                    Failures = table.Column<int>(type: "integer", nullable: false),
                    Refusals = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserTranscriptionUsages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UserTranscriptionUsages_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalSchema: "user",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UserTranscriptionParts",
                schema: "user",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TranscriptionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Role = table.Column<int>(type: "integer", nullable: false),
                    StreamId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    TimestampOffset = table.Column<double>(type: "double precision", nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    StoragePath = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    JobIndex = table.Column<int>(type: "integer", nullable: true),
                    Sent = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserTranscriptionParts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UserTranscriptionParts_UserTranscriptions_TranscriptionId",
                        column: x => x.TranscriptionId,
                        principalSchema: "user",
                        principalTable: "UserTranscriptions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserTranscriptionPart_TranscriptionId_Sequence",
                schema: "user",
                table: "UserTranscriptionParts",
                columns: new[] { "TranscriptionId", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_UserTranscription_Active_LastUploadAt",
                schema: "user",
                table: "UserTranscriptions",
                column: "LastUploadAt",
                filter: "\"Status\" = 2");

            migrationBuilder.CreateIndex(
                name: "IX_UserTranscription_JobQueuedAt",
                schema: "user",
                table: "UserTranscriptions",
                column: "JobQueuedAt",
                filter: "\"JobId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_UserTranscription_Uploading_UpdatedAt",
                schema: "user",
                table: "UserTranscriptions",
                column: "UpdatedAt",
                filter: "\"Status\" = 0");

            migrationBuilder.CreateIndex(
                name: "IX_UserTranscription_UserId_CreatedAt",
                schema: "user",
                table: "UserTranscriptions",
                columns: new[] { "UserId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_UserTranscription_UserId_Source_ExternalId",
                schema: "user",
                table: "UserTranscriptions",
                columns: new[] { "UserId", "Source", "ExternalId" });

            migrationBuilder.CreateIndex(
                name: "IX_UserTranscription_UserId_WaitingFiles",
                schema: "user",
                table: "UserTranscriptions",
                column: "UserId",
                filter: "\"Method\" <> 1 AND \"Status\" IN (0, 1, 3)");

            migrationBuilder.CreateIndex(
                name: "IX_UserTranscriptionUsage_Hour",
                schema: "user",
                table: "UserTranscriptionUsages",
                column: "Hour");

            migrationBuilder.CreateIndex(
                name: "IX_UserTranscriptionUsage_UserId_Hour_Channel",
                schema: "user",
                table: "UserTranscriptionUsages",
                columns: new[] { "UserId", "Hour", "Channel" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UserTranscriptionParts",
                schema: "user");

            migrationBuilder.DropTable(
                name: "UserTranscriptionUsages",
                schema: "user");

            migrationBuilder.DropTable(
                name: "UserTranscriptions",
                schema: "user");
        }
    }
}
