using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MovieTV.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFeedLikesAndConversationStarter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StartedById",
                table: "Conversations",
                type: "TEXT",
                maxLength: 450,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FeedLikes",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UserId = table.Column<string>(type: "TEXT", nullable: false),
                    ActivityKey = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FeedLikes", x => x.Id);
                    table.CheckConstraint("CK_FeedLikes_Key", "length(ActivityKey) > 0");
                    table.ForeignKey(
                        name: "FK_FeedLikes_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_StartedById_CreatedUtc",
                table: "Conversations",
                columns: new[] { "StartedById", "CreatedUtc" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Conversations_Starter",
                table: "Conversations",
                sql: "StartedById IS NULL OR StartedById = UserLowId OR StartedById = UserHighId");

            migrationBuilder.CreateIndex(
                name: "IX_FeedLikes_ActivityKey",
                table: "FeedLikes",
                column: "ActivityKey");

            migrationBuilder.CreateIndex(
                name: "IX_FeedLikes_UserId_ActivityKey",
                table: "FeedLikes",
                columns: new[] { "UserId", "ActivityKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FeedLikes");

            migrationBuilder.DropIndex(
                name: "IX_Conversations_StartedById_CreatedUtc",
                table: "Conversations");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Conversations_Starter",
                table: "Conversations");

            migrationBuilder.DropColumn(
                name: "StartedById",
                table: "Conversations");
        }
    }
}
