using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.Example.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class add_examplemodule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "example");

            migrationBuilder.CreateTable(
                name: "OutboxMessages",
                schema: "example",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false, comment: "識別主鍵"),
                    CorrelationId = table.Column<string>(type: "nvarchar(max)", nullable: true, comment: "關聯 ID：代表整個業務流程的追蹤編號 (由前端或 API 傳入)"),
                    CausationId = table.Column<string>(type: "nvarchar(max)", nullable: true, comment: "誘發 ID：代表觸發此事件的具體 Command 名稱或 ID"),
                    Type = table.Column<string>(type: "nvarchar(max)", nullable: false, comment: "事件的完整型別名稱 (包含 Namespace)，用於還原物件"),
                    Content = table.Column<string>(type: "nvarchar(max)", nullable: false, comment: "事件序列化後的 JSON 內容"),
                    OccurredOnUtc = table.Column<DateTime>(type: "datetime2", nullable: false, comment: "事件發生的原始時間 (UTC)"),
                    ProcessedOnUtc = table.Column<DateTime>(type: "datetime2", nullable: true, comment: "訊息被成功處理的時間。若為 NULL 且 IsDead 為 false，表示待處理；若為 1900-01-01，表示正被某個 Worker 鎖定處理中。"),
                    ScheduledAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true, comment: "預計下次重試的時間 (UTC)。用於實作「指數退避」，避免失敗後立即重試造成系統壓力。"),
                    RetryCount = table.Column<int>(type: "int", nullable: false, comment: "目前已重試的次數"),
                    IsDead = table.Column<bool>(type: "bit", nullable: false, comment: "當 RetryCount 超過閾值後標記為 true，背景服務將不再主動抓取。"),
                    LastError = table.Column<string>(type: "nvarchar(max)", nullable: true, comment: "最後一次處理失敗的錯誤訊息內容，便於維運排錯")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboxMessages", x => x.Id);
                },
                comment: "Outbox 訊息實體，用於實作「發佈者確認」模式 (Publisher Confirmed)");

            migrationBuilder.CreateTable(
                name: "Samples",
                schema: "example",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false, comment: "識別碼")
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Code = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false, comment: "代碼（唯一，僅計未刪除資料）"),
                    Name = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, comment: "名稱"),
                    Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true, comment: "說明"),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true, comment: "是否啟用"),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false, comment: "建立者"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "建立時間 (UTC)"),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true, comment: "更新者"),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true, comment: "更新時間 (UTC)"),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false, comment: "是否已刪除（軟刪除）"),
                    DeletedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true, comment: "刪除者"),
                    DeletedOnUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true, comment: "刪除時間 (UTC)")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Samples", x => x.Id);
                },
                comment: "範例實體");

            migrationBuilder.CreateTable(
                name: "SampleAttachments",
                schema: "example",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false, comment: "識別碼"),
                    SampleId = table.Column<int>(type: "int", nullable: false, comment: "所屬範例 Id"),
                    FileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, comment: "檔案管理（FMS）回傳的檔案 Id"),
                    OriginalFileName = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, comment: "使用者上傳時的原始檔名"),
                    ContentType = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, comment: "MIME 類型"),
                    FileSize = table.Column<long>(type: "bigint", nullable: false, comment: "檔案大小（位元組）"),
                    Sha256 = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, comment: "原始內容 SHA-256（十六進位）"),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false, comment: "建立者"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "建立時間 (UTC)"),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true, comment: "更新者"),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true, comment: "更新時間 (UTC)"),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false, comment: "是否已刪除（軟刪除）"),
                    DeletedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true, comment: "刪除者"),
                    DeletedOnUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true, comment: "刪除時間 (UTC)")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SampleAttachments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SampleAttachments_Samples_SampleId",
                        column: x => x.SampleId,
                        principalSchema: "example",
                        principalTable: "Samples",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                },
                comment: "範例附件（檔案本體存放於 FMS）");

            migrationBuilder.CreateIndex(
                name: "IX_SampleAttachments_IsDeleted",
                schema: "example",
                table: "SampleAttachments",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_SampleAttachments_SampleId",
                schema: "example",
                table: "SampleAttachments",
                column: "SampleId");

            migrationBuilder.CreateIndex(
                name: "UX_SampleAttachments_FileId",
                schema: "example",
                table: "SampleAttachments",
                column: "FileId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Samples_IsDeleted",
                schema: "example",
                table: "Samples",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "UX_Samples_Code",
                schema: "example",
                table: "Samples",
                column: "Code",
                unique: true,
                filter: "[IsDeleted] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OutboxMessages",
                schema: "example");

            migrationBuilder.DropTable(
                name: "SampleAttachments",
                schema: "example");

            migrationBuilder.DropTable(
                name: "Samples",
                schema: "example");
        }
    }
}
