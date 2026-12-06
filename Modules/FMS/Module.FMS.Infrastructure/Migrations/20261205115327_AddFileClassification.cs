using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.FMS.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFileClassification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Classification",
                schema: "fms",
                table: "FileMetadatas",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Internal",
                comment: "機密等級：Public 公開 / Internal 內部 / Confidential 機密 / TopSecret 極機密；決定加密、遮蔽、浮水印政策");

            migrationBuilder.CreateIndex(
                name: "IX_FileMetadatas_Classification",
                schema: "fms",
                table: "FileMetadatas",
                column: "Classification");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_FileMetadatas_Classification",
                schema: "fms",
                table: "FileMetadatas");

            migrationBuilder.DropColumn(
                name: "Classification",
                schema: "fms",
                table: "FileMetadatas");
        }
    }
}
