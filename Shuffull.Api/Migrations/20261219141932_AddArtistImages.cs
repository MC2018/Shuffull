using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shuffull.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddArtistImages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ImageAttempts",
                table: "Artists",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ImageHandOuts",
                table: "Artists",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ImageHash",
                table: "Artists",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImageSource",
                table: "Artists",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextImageAttemptAt",
                table: "Artists",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "Version",
                table: "Artists",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            // The app pages GET /api/v1/artists/changed on (Version, ArtistId). Give every existing artist its own
            // Version (house rule: a bulk write to prod gives every row its own Version), counted back from now so no
            // existing row sits ahead of an artist created after the migration.
            migrationBuilder.Sql("""
                UPDATE "Artists" a SET "Version" = v.ver
                FROM (SELECT "ArtistId", date_trunc('milliseconds', now())
                             - row_number() OVER (ORDER BY "ArtistId") * interval '1 millisecond' AS ver
                      FROM "Artists") v
                WHERE a."ArtistId" = v."ArtistId";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Artists_Version",
                table: "Artists",
                column: "Version");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Artists_Version",
                table: "Artists");

            migrationBuilder.DropColumn(
                name: "ImageAttempts",
                table: "Artists");

            migrationBuilder.DropColumn(
                name: "ImageHandOuts",
                table: "Artists");

            migrationBuilder.DropColumn(
                name: "ImageHash",
                table: "Artists");

            migrationBuilder.DropColumn(
                name: "ImageSource",
                table: "Artists");

            migrationBuilder.DropColumn(
                name: "NextImageAttemptAt",
                table: "Artists");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "Artists");
        }
    }
}
