using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PhysLIMS.API.Migrations
{
    /// <inheritdoc />
    public partial class AddSystemSettingFieldDescriptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SystemSettingFieldDescriptions",
                schema: "core",
                columns: table => new
                {
                    CategoryCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, comment: "類別代碼（例如 cors、database-settings）"),
                    FieldPath = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, comment: "欄位路徑（camelCase，巢狀以 . 分隔；動態名稱以 * 表示，例如 strategies.*.keyAlias）"),
                    Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false, comment: "欄位說明文字"),
                    IsCustomized = table.Column<bool>(type: "bit", nullable: false, comment: "是否已被人工自訂；true 時啟動種子不覆蓋"),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "更新時間")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SystemSettingFieldDescriptions", x => new { x.CategoryCode, x.FieldPath });
                },
                comment: "系統配置唯讀系統參數的欄位說明；由程式內建預設值於啟動時寫入，IsCustomized 為 true 的列不被覆蓋。");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SystemSettingFieldDescriptions",
                schema: "core");
        }
    }
}
