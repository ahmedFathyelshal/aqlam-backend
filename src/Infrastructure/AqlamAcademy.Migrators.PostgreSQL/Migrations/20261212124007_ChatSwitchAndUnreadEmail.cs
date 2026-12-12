using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AqlamAcademy.Migrators.PostgreSQL.Migrations
{
    /// <inheritdoc />
    public partial class ChatSwitchAndUnreadEmail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ChatEnabled",
                schema: "Organizations",
                table: "Organizations",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "HighEmailedAtUtc",
                schema: "Communication",
                table: "ChatConversations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LowEmailedAtUtc",
                schema: "Communication",
                table: "ChatConversations",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ChatEnabled",
                schema: "Organizations",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "HighEmailedAtUtc",
                schema: "Communication",
                table: "ChatConversations");

            migrationBuilder.DropColumn(
                name: "LowEmailedAtUtc",
                schema: "Communication",
                table: "ChatConversations");
        }
    }
}
