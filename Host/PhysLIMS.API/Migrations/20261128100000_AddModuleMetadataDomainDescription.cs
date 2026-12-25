using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PhysLIMS.API.Dbcontexts;

#nullable disable

namespace PhysLIMS.API.Migrations
{
    /// <summary>
    /// 模組管理：ModuleMetadatas 新增領域分類 (Domain) 與模組說明 (Description)，載入模組時由 [assembly: Module] 同步。
    /// </summary>
    [DbContext(typeof(PhysLIMSDbContext))]
    [Migration("20261128100000_AddModuleMetadataDomainDescription")]
    public partial class AddModuleMetadataDomainDescription : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Description",
                schema: "core",
                table: "ModuleMetadatas",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true,
                comment: "模組說明，取自 [assembly: Module] 的 Description；載入模組時同步。");

            migrationBuilder.AddColumn<string>(
                name: "Domain",
                schema: "core",
                table: "ModuleMetadatas",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true,
                comment: "領域分類，取自 [assembly: Module] 的 Domain；載入模組時同步。");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "Description", schema: "core", table: "ModuleMetadatas");
            migrationBuilder.DropColumn(name: "Domain", schema: "core", table: "ModuleMetadatas");
        }
    }
}
