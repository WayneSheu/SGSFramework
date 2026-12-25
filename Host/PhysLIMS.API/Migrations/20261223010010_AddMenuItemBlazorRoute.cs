using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PhysLIMS.API.Migrations
{
    /// <inheritdoc />
    public partial class AddMenuItemBlazorRoute : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BlazorRoute",
                schema: "core",
                table: "MenuItems",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true,
                comment: "Blazor 前端路由路徑 (選填，未設定時沿用 Route)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BlazorRoute",
                schema: "core",
                table: "MenuItems");
        }
    }
}
