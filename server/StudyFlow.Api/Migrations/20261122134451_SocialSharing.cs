using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StudyFlow.Api.Migrations
{
    /// <inheritdoc />
    public partial class SocialSharing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AutoShareAchievements",
                table: "AspNetUsers",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AutoShareWeeklyGoals",
                table: "AspNetUsers",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "SharedPosts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AuthorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<byte>(type: "tinyint", nullable: false),
                    AchievementId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    WeekStart = table.Column<DateOnly>(type: "date", nullable: true),
                    GoalMinutes = table.Column<int>(type: "int", nullable: true),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SharedPosts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SharedPosts_AspNetUsers_AuthorId",
                        column: x => x.AuthorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ShowcaseItems",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    AchievementId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShowcaseItems", x => new { x.UserId, x.Position });
                    table.CheckConstraint("CK_ShowcaseItems_Position", "[Position] >= 0 AND [Position] < 3");
                    table.ForeignKey(
                        name: "FK_ShowcaseItems_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PostReactions",
                columns: table => new
                {
                    PostId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<byte>(type: "tinyint", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PostReactions", x => new { x.PostId, x.UserId });
                    table.ForeignKey(
                        name: "FK_PostReactions_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PostReactions_SharedPosts_PostId",
                        column: x => x.PostId,
                        principalTable: "SharedPosts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PostReactions_UserId",
                table: "PostReactions",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_SharedPosts_AuthorId",
                table: "SharedPosts",
                column: "AuthorId");

            migrationBuilder.CreateIndex(
                name: "IX_SharedPosts_AuthorId_AchievementId_Achievement",
                table: "SharedPosts",
                columns: new[] { "AuthorId", "AchievementId" },
                unique: true,
                filter: "[Kind] = 1 AND [AchievementId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SharedPosts_AuthorId_WeekStart_WeeklyGoal",
                table: "SharedPosts",
                columns: new[] { "AuthorId", "WeekStart" },
                unique: true,
                filter: "[Kind] = 2 AND [WeekStart] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SharedPosts_CreatedAtUtc_Id",
                table: "SharedPosts",
                columns: new[] { "CreatedAtUtc", "Id" },
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "IX_ShowcaseItems_UserId_AchievementId",
                table: "ShowcaseItems",
                columns: new[] { "UserId", "AchievementId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PostReactions");

            migrationBuilder.DropTable(
                name: "ShowcaseItems");

            migrationBuilder.DropTable(
                name: "SharedPosts");

            migrationBuilder.DropColumn(
                name: "AutoShareAchievements",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "AutoShareWeeklyGoals",
                table: "AspNetUsers");
        }
    }
}
