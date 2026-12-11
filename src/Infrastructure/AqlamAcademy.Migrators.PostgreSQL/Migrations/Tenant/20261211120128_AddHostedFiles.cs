using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AqlamAcademy.Migrators.PostgreSQL.Migrations.Tenant
{
    /// <inheritdoc />
    public partial class AddHostedFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Kind",
                schema: "Courses",
                table: "VideoAssets",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<Guid>(
                name: "FileAssetId",
                schema: "Courses",
                table: "LessonResources",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_LessonResources_FileAssetId",
                schema: "Courses",
                table: "LessonResources",
                column: "FileAssetId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LessonResources_FileAssetId",
                schema: "Courses",
                table: "LessonResources");

            migrationBuilder.DropColumn(
                name: "Kind",
                schema: "Courses",
                table: "VideoAssets");

            migrationBuilder.DropColumn(
                name: "FileAssetId",
                schema: "Courses",
                table: "LessonResources");
        }
    }
}
