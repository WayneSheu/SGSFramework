using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PhysLIMS.API.Migrations
{
    /// <inheritdoc />
    public partial class AddSystemConfigurations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SystemConfigurations",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false, comment: "識別主鍵"),
                    ScopeType = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, comment: "範圍類型：System（主系統）/ Plugin（外掛模組）"),
                    ModuleCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, comment: "所屬模組代碼；System 範圍固定為空字串"),
                    Category = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, comment: "參數分類（前端分組顯示）"),
                    SetupGuide = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true, comment: "設定指引（說明如何取得或設定此參數）"),
                    EffectiveStage = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, comment: "生效階段：Deploy（部署寫入、唯讀）/ Startup（重啟或重載後生效）/ Runtime（儲存後立即生效）"),
                    ParamName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, comment: "參數名稱"),
                    Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false, comment: "參數說明"),
                    DefaultValue = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true, comment: "預設值（IsMasked 為 true 時，此欄不得存放機密）"),
                    ParamValue = table.Column<string>(type: "nvarchar(max)", maxLength: 8000, nullable: true, comment: "參數值；IsMasked 為 true 時儲存密文（enc:v1: 前綴）"),
                    IsMasked = table.Column<bool>(type: "bit", nullable: false, comment: "是否遮蔽：true 時前端僅顯示遮罩，且參數值以密文儲存"),
                    IsRequired = table.Column<bool>(type: "bit", nullable: false, comment: "是否必填：true 時不可儲存為空值"),
                    IsReadOnly = table.Column<bool>(type: "bit", nullable: false, comment: "是否唯讀：true 時不可由前端修改"),
                    Version = table.Column<long>(type: "bigint", nullable: false, comment: "版本：樂觀鎖與快取同步戳記，每次更新遞增"),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "更新時間"),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true, comment: "更新者名稱")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SystemConfigurations", x => x.Id);
                    table.CheckConstraint("CK_SystemConfigurations_EffectiveStage", "[EffectiveStage] IN ('Deploy','Startup','Runtime')");
                    table.CheckConstraint("CK_SystemConfigurations_ModuleCode", "([ScopeType] = 'System' AND [ModuleCode] = '') OR ([ScopeType] = 'Plugin' AND [ModuleCode] <> '')");
                    table.CheckConstraint("CK_SystemConfigurations_ScopeType", "[ScopeType] IN ('System','Plugin')");
                },
                comment: "配置管理參數：集中管理主系統與外掛模組參數，支援執行期讀取與前端動態渲染。");

            migrationBuilder.CreateIndex(
                name: "IX_SystemConfigurations_ScopeType_ModuleCode_Category",
                schema: "core",
                table: "SystemConfigurations",
                columns: new[] { "ScopeType", "ModuleCode", "Category" });

            migrationBuilder.CreateIndex(
                name: "IX_SystemConfigurations_ScopeType_ModuleCode_ParamName",
                schema: "core",
                table: "SystemConfigurations",
                columns: new[] { "ScopeType", "ModuleCode", "ParamName" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SystemConfigurations",
                schema: "core");
        }
    }
}
