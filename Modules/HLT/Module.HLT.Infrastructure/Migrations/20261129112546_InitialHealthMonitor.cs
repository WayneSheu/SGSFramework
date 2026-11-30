using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.HLT.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialHealthMonitor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "hlt");

            migrationBuilder.CreateTable(
                name: "OutboxMessages",
                schema: "hlt",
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
                name: "ProbeResults",
                schema: "hlt",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ProbeName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, comment: "探針名稱，例如 core-db"),
                    Status = table.Column<int>(type: "int", nullable: false, comment: "狀態：0=Healthy 1=Degraded 2=Unhealthy"),
                    DurationMs = table.Column<int>(type: "int", nullable: false, comment: "執行耗時（毫秒）"),
                    Message = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true, comment: "說明（已截斷；不含連線字串等機敏資訊）"),
                    CheckedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "檢查時間 (UTC)")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProbeResults", x => x.Id);
                },
                comment: "每次探針執行的結果歷史；依 HealthMonitor:RetentionDays 清除");

            migrationBuilder.CreateTable(
                name: "ProbeStates",
                schema: "hlt",
                columns: table => new
                {
                    ProbeName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false, comment: "目前狀態：0=Healthy 1=Degraded 2=Unhealthy"),
                    ConsecutiveFailures = table.Column<int>(type: "int", nullable: false, comment: "連續非 Healthy 次數"),
                    AlertSent = table.Column<bool>(type: "bit", nullable: false, comment: "是否已發出告警（恢復時據此發出恢復通知）"),
                    LastChangedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "最後一次狀態轉換時間 (UTC)"),
                    LastCheckedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "最後檢查時間 (UTC)"),
                    LastMessage = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true, comment: "最後一次說明")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProbeStates", x => x.ProbeName);
                },
                comment: "每個探針一列的目前狀態，供轉換偵測與告警");

            migrationBuilder.CreateIndex(
                name: "IX_hlt_OutboxMessages_CorrelationId",
                schema: "hlt",
                table: "OutboxMessages",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_hlt_OutboxMessages_FetchPending",
                schema: "hlt",
                table: "OutboxMessages",
                columns: new[] { "ProcessedOnUtc", "IsDead", "ScheduledAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ProbeResults_CheckedAtUtc",
                schema: "hlt",
                table: "ProbeResults",
                column: "CheckedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_ProbeResults_ProbeName_CheckedAtUtc",
                schema: "hlt",
                table: "ProbeResults",
                columns: new[] { "ProbeName", "CheckedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OutboxMessages",
                schema: "hlt");

            migrationBuilder.DropTable(
                name: "ProbeResults",
                schema: "hlt");

            migrationBuilder.DropTable(
                name: "ProbeStates",
                schema: "hlt");
        }
    }
}
