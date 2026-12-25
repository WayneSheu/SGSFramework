using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PhysLIMS.API.Migrations
{
    /// <inheritdoc />
    public partial class Update_Menuitem_Customization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CustomizedFields",
                schema: "core",
                table: "MenuItems",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true,
                comment: "已手動自訂的欄位清單 (逗號分隔)");

            migrationBuilder.AddColumn<bool>(
                name: "IsCustomized",
                schema: "core",
                table: "MenuItems",
                type: "bit",
                nullable: false,
                defaultValue: false,
                comment: "是否手動自訂 (避免系統重啟同步時覆寫使用者調整)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CustomizedFields",
                schema: "core",
                table: "MenuItems");

            migrationBuilder.DropColumn(
                name: "IsCustomized",
                schema: "core",
                table: "MenuItems");
        }
    }
}
