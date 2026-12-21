using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StudyFlow.Api.Migrations
{
    /// <inheritdoc />
    public partial class AccountEmailCodeLimits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SecurityStampDigest",
                table: "RefreshSessions",
                type: "char(22)",
                unicode: false,
                fixedLength: true,
                maxLength: 22,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "WindowFailedAttempts",
                table: "EmailCodes",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WindowSendCount",
                table: "EmailCodes",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "WindowStartedAtUtc",
                table: "EmailCodes",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SecurityStampDigest",
                table: "RefreshSessions");

            migrationBuilder.DropColumn(
                name: "WindowFailedAttempts",
                table: "EmailCodes");

            migrationBuilder.DropColumn(
                name: "WindowSendCount",
                table: "EmailCodes");

            migrationBuilder.DropColumn(
                name: "WindowStartedAtUtc",
                table: "EmailCodes");
        }
    }
}
