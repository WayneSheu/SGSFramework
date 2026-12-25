using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.FMS.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFileSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FileSettingChangeLogs",
                schema: "fms",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false, comment: "識別主鍵"),
                    Action = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false, comment: "動作：Update / Reset"),
                    Summary = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false, comment: "異動摘要（欄位：舊值 → 新值）"),
                    ChangedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false, comment: "異動者"),
                    ChangedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "異動時間（UTC）")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FileSettingChangeLogs", x => x.Id);
                },
                comment: "檔案管理配置異動紀錄：每次儲存或還原預設的差異摘要");

            migrationBuilder.CreateTable(
                name: "FileSettings",
                schema: "fms",
                columns: table => new
                {
                    Key = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, comment: "設定鍵"),
                    Value = table.Column<string>(type: "nvarchar(max)", nullable: false, comment: "設定內容（JSON）"),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "最後更新時間（UTC）；多節點以此判斷是否需重新載入"),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false, comment: "最後更新者")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FileSettings", x => x.Key);
                },
                comment: "檔案管理配置覆蓋：JSON 文件（非機密），優先於 appsettings；機密仍走環境變數");

            migrationBuilder.CreateIndex(
                name: "IX_FileSettingChangeLogs_ChangedAtUtc",
                schema: "fms",
                table: "FileSettingChangeLogs",
                column: "ChangedAtUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FileSettingChangeLogs",
                schema: "fms");

            migrationBuilder.DropTable(
                name: "FileSettings",
                schema: "fms");
        }
    }
}
