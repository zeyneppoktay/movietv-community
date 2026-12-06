using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MovieTV.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddReviewTitleAndModeration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RemovedBy",
                table: "Reviews",
                type: "TEXT",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RemovedUtc",
                table: "Reviews",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Title",
                table: "Reviews",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_Reviews_IsRemoved_CreatedUtc",
                table: "Reviews",
                columns: new[] { "IsRemoved", "CreatedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Reviews_IsRemoved_CreatedUtc",
                table: "Reviews");

            migrationBuilder.DropColumn(
                name: "RemovedBy",
                table: "Reviews");

            migrationBuilder.DropColumn(
                name: "RemovedUtc",
                table: "Reviews");

            migrationBuilder.DropColumn(
                name: "Title",
                table: "Reviews");
        }
    }
}
