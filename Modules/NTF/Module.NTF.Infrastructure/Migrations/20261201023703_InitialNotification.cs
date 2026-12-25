using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.NTF.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialNotification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "ntf");

            migrationBuilder.CreateTable(
                name: "OutboxMessages",
                schema: "ntf",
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
                name: "PushSubscriptions",
                schema: "ntf",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, comment: "訂閱使用者識別碼"),
                    Endpoint = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false, comment: "推播服務端點 URL"),
                    EndpointHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false, comment: "端點 SHA-256 雜湊（hex），唯一索引用"),
                    P256dh = table.Column<string>(type: "varchar(256)", unicode: false, maxLength: 256, nullable: false, comment: "用戶端公鑰 p256dh (base64url)"),
                    Auth = table.Column<string>(type: "varchar(256)", unicode: false, maxLength: 256, nullable: false, comment: "用戶端驗證金鑰 auth (base64url)"),
                    UserAgent = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true, comment: "訂閱時的瀏覽器 User-Agent（截斷）"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "建立時間 (UTC)"),
                    LastSuccessAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true, comment: "最後一次成功推播時間 (UTC)"),
                    FailureCount = table.Column<int>(type: "int", nullable: false, comment: "連續推播失敗次數（非 404/410 的暫時性錯誤）")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PushSubscriptions", x => x.Id);
                },
                comment: "使用者瀏覽器的 Web Push 訂閱端點；推播服務回應 404/410 時自動刪除");

            migrationBuilder.CreateTable(
                name: "UserNotifications",
                schema: "ntf",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, comment: "收件使用者識別碼 (ApplicationUser.Id)"),
                    Category = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false, comment: "分類：approval / reminder / system / announcement 或模組自訂"),
                    Severity = table.Column<int>(type: "int", nullable: false, comment: "嚴重度：0=Info 1=Warning 2=Critical"),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, comment: "標題"),
                    Message = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false, comment: "內容（純文字）"),
                    Url = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true, comment: "點擊導向的站內相對路徑"),
                    SourceModule = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true, comment: "來源模組，例如 SGS.Modules.PMS"),
                    SourceRef = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true, comment: "來源參考（業務單號等）"),
                    DedupKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true, comment: "去重鍵：同一使用者相同去重鍵只保留一筆"),
                    IsRead = table.Column<bool>(type: "bit", nullable: false, comment: "是否已讀"),
                    ReadAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true, comment: "已讀時間 (UTC)"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "建立時間 (UTC)")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserNotifications", x => x.Id);
                },
                comment: "站內通知中心的每位使用者通知；已讀逾 Notification:ReadRetentionDays、未讀逾 UnreadRetentionDays 由排程清除");

            migrationBuilder.CreateIndex(
                name: "IX_ntf_OutboxMessages_CorrelationId",
                schema: "ntf",
                table: "OutboxMessages",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_ntf_OutboxMessages_FetchPending",
                schema: "ntf",
                table: "OutboxMessages",
                columns: new[] { "ProcessedOnUtc", "IsDead", "ScheduledAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PushSubscriptions_EndpointHash",
                schema: "ntf",
                table: "PushSubscriptions",
                column: "EndpointHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PushSubscriptions_UserId",
                schema: "ntf",
                table: "PushSubscriptions",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_UserNotifications_CreatedAtUtc",
                schema: "ntf",
                table: "UserNotifications",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_UserNotifications_UserId_DedupKey",
                schema: "ntf",
                table: "UserNotifications",
                columns: new[] { "UserId", "DedupKey" },
                unique: true,
                filter: "[DedupKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_UserNotifications_UserId_IsRead_CreatedAtUtc",
                schema: "ntf",
                table: "UserNotifications",
                columns: new[] { "UserId", "IsRead", "CreatedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OutboxMessages",
                schema: "ntf");

            migrationBuilder.DropTable(
                name: "PushSubscriptions",
                schema: "ntf");

            migrationBuilder.DropTable(
                name: "UserNotifications",
                schema: "ntf");
        }
    }
}
