using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jiten.Core.Migrations.UserDb
{
    /// <inheritdoc />
    public partial class DropUserCoveragesAndRedundantIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UserCoverages",
                schema: "user");

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "user"."IX_UserCoverageChunks_UserId";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "user"."IX_FsrsCards_UserId";
                                 """, suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UserCoverages",
                schema: "user",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeckId = table.Column<int>(type: "integer", nullable: false),
                    Coverage = table.Column<double>(type: "double precision", nullable: false),
                    UniqueCoverage = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserCoverages", x => new { x.UserId, x.DeckId });
                    table.ForeignKey(
                        name: "FK_UserCoverages_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalSchema: "user",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "user"."IX_UserCoverageChunks_UserId";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 CREATE INDEX CONCURRENTLY "IX_UserCoverageChunks_UserId"
                                 ON "user"."UserCoverageChunks" ("UserId");
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 DROP INDEX CONCURRENTLY IF EXISTS "user"."IX_FsrsCards_UserId";
                                 """, suppressTransaction: true);

            migrationBuilder.Sql("""
                                 CREATE INDEX CONCURRENTLY "IX_FsrsCards_UserId"
                                 ON "user"."FsrsCards" ("UserId");
                                 """, suppressTransaction: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserCoverage_UserId",
                schema: "user",
                table: "UserCoverages",
                column: "UserId");
        }
    }
}
