using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shuffull.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddAlertPickUp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Body",
                table: "AlertStates",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PickedUpAtUtc",
                table: "AlertStates",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PickedUpLevel",
                table: "AlertStates",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "WaitingSinceUtc",
                table: "AlertStates",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Body",
                table: "AlertStates");

            migrationBuilder.DropColumn(
                name: "PickedUpAtUtc",
                table: "AlertStates");

            migrationBuilder.DropColumn(
                name: "PickedUpLevel",
                table: "AlertStates");

            migrationBuilder.DropColumn(
                name: "WaitingSinceUtc",
                table: "AlertStates");
        }
    }
}
