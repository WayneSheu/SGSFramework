using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.FMS.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFileDescription : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "Classification",
                schema: "fms",
                table: "FileMetadatas",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                comment: "機密等級：Public 公開 / Internal 內部 / Confidential 機密 / TopSecret 極機密；決定加密、遮蔽、浮水印政策",
                oldClrType: typeof(string),
                oldType: "nvarchar(20)",
                oldMaxLength: 20,
                oldDefaultValue: "Internal",
                oldComment: "機密等級：Public 公開 / Internal 內部 / Confidential 機密 / TopSecret 極機密；決定加密、遮蔽、浮水印政策");

            migrationBuilder.AddColumn<string>(
                name: "Description",
                schema: "fms",
                table: "FileMetadatas",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true,
                comment: "檔案說明（上傳時填寫，選填）");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Description",
                schema: "fms",
                table: "FileMetadatas");

            migrationBuilder.AlterColumn<string>(
                name: "Classification",
                schema: "fms",
                table: "FileMetadatas",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Internal",
                comment: "機密等級：Public 公開 / Internal 內部 / Confidential 機密 / TopSecret 極機密；決定加密、遮蔽、浮水印政策",
                oldClrType: typeof(string),
                oldType: "nvarchar(20)",
                oldMaxLength: 20,
                oldComment: "機密等級：Public 公開 / Internal 內部 / Confidential 機密 / TopSecret 極機密；決定加密、遮蔽、浮水印政策");
        }
    }
}
