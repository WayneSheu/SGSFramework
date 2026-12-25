using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.AGW.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialAiGateway : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "agw");

            migrationBuilder.CreateTable(
                name: "Budgets",
                schema: "agw",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Scope = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, comment: "範圍：Lab / Project / Module"),
                    ScopeKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, comment: "範圍鍵值：實驗室 Id、專案 Id 或模組代碼"),
                    DisplayName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, comment: "顯示名稱"),
                    MonthlyTokenLimit = table.Column<long>(type: "bigint", nullable: true, comment: "每月 Token 上限（空值＝不限）"),
                    MonthlyCostLimit = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: true, comment: "每月成本上限（空值＝不限）"),
                    RequestsPerMinute = table.Column<int>(type: "int", nullable: true, comment: "每分鐘請求數上限（空值＝不限）"),
                    TokensPerMinute = table.Column<int>(type: "int", nullable: true, comment: "每分鐘 Token 上限（空值＝不限）"),
                    Action = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, comment: "超限處置：Warn / Block"),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, comment: "是否啟用"),
                    CreatedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, comment: "建立者"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "建立時間 (UTC)"),
                    UpdatedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true, comment: "最後修改者"),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true, comment: "最後修改時間 (UTC)"),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Budgets", x => x.Id);
                },
                comment: "依實驗室、專案或模組設定的 AI Token、成本與速率上限");

            migrationBuilder.CreateTable(
                name: "OutboxMessages",
                schema: "agw",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false, comment: "識別主鍵"),
                    CorrelationId = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: true, comment: "關聯 ID：代表整個業務流程的追蹤編號 (由前端或 API 傳入)"),
                    CausationId = table.Column<string>(type: "varchar(200)", unicode: false, maxLength: 200, nullable: true, comment: "誘發 ID：代表觸發此事件的具體 Command 名稱或 ID"),
                    Type = table.Column<string>(type: "varchar(500)", unicode: false, maxLength: 500, nullable: false, comment: "事件的完整型別名稱 (包含 Namespace)，用於還原物件"),
                    Content = table.Column<string>(type: "nvarchar(max)", nullable: false, comment: "事件序列化後的 JSON 內容"),
                    OccurredOnUtc = table.Column<DateTime>(type: "datetime2", nullable: false, comment: "事件發生的原始時間 (UTC)"),
                    ProcessedOnUtc = table.Column<DateTime>(type: "datetime2", nullable: true, comment: "訊息被成功處理的時間。若為 NULL 且 IsDead 為 false，表示待處理；若為 1900-01-01，表示正被某個 Worker 鎖定處理中。"),
                    ScheduledAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true, comment: "預計下次重試的時間 (UTC)。用於實作「指數退避」，避免失敗後立即重試造成系統壓力。"),
                    RetryCount = table.Column<int>(type: "int", nullable: false, defaultValue: 0, comment: "目前已重試的次數"),
                    IsDead = table.Column<bool>(type: "bit", nullable: false, defaultValue: false, comment: "當 RetryCount 超過閾值後標記為 true，背景服務將不再主動抓取。"),
                    LastError = table.Column<string>(type: "nvarchar(max)", nullable: true, comment: "最後一次處理失敗的錯誤訊息內容，便於維運排錯")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboxMessages", x => x.Id);
                },
                comment: "Outbox 訊息實體，用於實作「發佈者確認」模式 (Publisher Confirmed)");

            migrationBuilder.CreateTable(
                name: "UsageRecords",
                schema: "agw",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OccurredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "發生時間 (UTC)"),
                    Module = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false, comment: "來源模組代碼"),
                    Workload = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, comment: "工作類型"),
                    LabId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true, comment: "歸屬實驗室 (TenantLabId)"),
                    ProjectId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true, comment: "歸屬專案"),
                    UserId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true, comment: "呼叫者使用者 Id"),
                    Target = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true, comment: "實際使用的目標名稱"),
                    Model = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true, comment: "實際使用的模型"),
                    IsCloud = table.Column<bool>(type: "bit", nullable: false, comment: "是否送往雲端"),
                    RouteReason = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true, comment: "路由原因代碼（例如溢出、備援）"),
                    InputTokens = table.Column<long>(type: "bigint", nullable: false, comment: "輸入 Token"),
                    OutputTokens = table.Column<long>(type: "bigint", nullable: false, comment: "輸出 Token"),
                    IsEstimated = table.Column<bool>(type: "bit", nullable: false, comment: "Token 是否為估算值（上游未回傳用量）"),
                    Cost = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false, comment: "成本（依目標單價計算）"),
                    Outcome = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false, comment: "結果"),
                    DurationMs = table.Column<int>(type: "int", nullable: false, comment: "耗時（毫秒，含排隊）"),
                    TraceId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true, comment: "追蹤識別碼")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UsageRecords", x => x.Id);
                },
                comment: "每次 AI 呼叫的 Token 與成本；不含提示詞與回應內容，依保留天數清除");

            migrationBuilder.CreateIndex(
                name: "IX_Budgets_Scope_ScopeKey",
                schema: "agw",
                table: "Budgets",
                columns: new[] { "Scope", "ScopeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_agw_OutboxMessages_CorrelationId",
                schema: "agw",
                table: "OutboxMessages",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_agw_OutboxMessages_FetchPending",
                schema: "agw",
                table: "OutboxMessages",
                columns: new[] { "ProcessedOnUtc", "IsDead", "ScheduledAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_UsageRecords_OccurredAtUtc",
                schema: "agw",
                table: "UsageRecords",
                column: "OccurredAtUtc")
                .Annotation("SqlServer:Include", new[] { "Module", "LabId", "ProjectId", "IsCloud", "InputTokens", "OutputTokens", "Cost" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Budgets",
                schema: "agw");

            migrationBuilder.DropTable(
                name: "OutboxMessages",
                schema: "agw");

            migrationBuilder.DropTable(
                name: "UsageRecords",
                schema: "agw");
        }
    }
}
