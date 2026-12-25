using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.FMS.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFileFolders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "FolderId",
                schema: "fms",
                table: "FileMetadatas",
                type: "uniqueidentifier",
                nullable: true,
                comment: "虛擬檔案目錄（fms.FileFolders）；未歸類為 null。僅整理用，不影響實體儲存位置");

            migrationBuilder.CreateTable(
                name: "FileFolders",
                schema: "fms",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false, comment: "識別主鍵"),
                    ParentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true, comment: "上層目錄；根目錄為 null"),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, comment: "目錄名稱（不含路徑分隔字元）"),
                    Path = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false, comment: "完整路徑（以 / 串接各層名稱），用於子樹查詢與唯一性；改名時連同子孫一併更新"),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false, comment: "建立人員"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "建立時間"),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true, comment: "最後異動人員"),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true, comment: "最後異動時間")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FileFolders", x => x.Id);
                },
                comment: "虛擬檔案目錄：資料庫中的樹狀整理結構，不影響實體儲存位置");

            migrationBuilder.CreateIndex(
                name: "IX_FileMetadatas_FolderId",
                schema: "fms",
                table: "FileMetadatas",
                column: "FolderId");

            migrationBuilder.CreateIndex(
                name: "IX_FileFolders_ParentId",
                schema: "fms",
                table: "FileFolders",
                column: "ParentId");

            migrationBuilder.CreateIndex(
                name: "IX_FileFolders_Path",
                schema: "fms",
                table: "FileFolders",
                column: "Path",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FileFolders",
                schema: "fms");

            migrationBuilder.DropIndex(
                name: "IX_FileMetadatas_FolderId",
                schema: "fms",
                table: "FileMetadatas");

            migrationBuilder.DropColumn(
                name: "FolderId",
                schema: "fms",
                table: "FileMetadatas");
        }
    }
}
