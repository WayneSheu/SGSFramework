using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PhysLIMS.API.Dbcontexts;

#nullable disable

namespace PhysLIMS.API.Migrations
{
    /// <summary>
    /// 系統功能管理：Controller 層級覆寫新增 IsMenu（預設 false），true 時該 Controller 寫入 MenuItems。
    /// </summary>
    [DbContext(typeof(PhysLIMSDbContext))]
    [Migration("20261128090000_AddControllerGroupOverrideIsMenu")]
    public partial class AddControllerGroupOverrideIsMenu : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsMenu",
                schema: "core",
                table: "FunctionGroupOverrides",
                type: "bit",
                nullable: false,
                defaultValue: false,
                comment: "Controller 層級：是否作為選單群組節點；預設 false，true 時寫入 MenuItems");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsMenu",
                schema: "core",
                table: "FunctionGroupOverrides");
        }
    }
}
