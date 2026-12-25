using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.AGW.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAiInsightsAndSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CacheResult",
                schema: "agw",
                table: "UsageRecords",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true,
                comment: "快取查詢結果：Miss / Exact / Semantic（空值＝未使用快取）");

            migrationBuilder.AddColumn<string>(
                name: "ErrorKind",
                schema: "agw",
                table: "UsageRecords",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true,
                comment: "最終失敗原因分類（空值＝成功）");

            migrationBuilder.AddColumn<int>(
                name: "Fallbacks",
                schema: "agw",
                table: "UsageRecords",
                type: "int",
                nullable: false,
                defaultValue: 0,
                comment: "更換模型目標次數");

            migrationBuilder.AddColumn<int>(
                name: "GuardHits",
                schema: "agw",
                table: "UsageRecords",
                type: "int",
                nullable: false,
                defaultValue: 0,
                comment: "提示防護命中的類別數");

            migrationBuilder.AddColumn<bool>(
                name: "HasDetail",
                schema: "agw",
                table: "UsageRecords",
                type: "bit",
                nullable: false,
                defaultValue: false,
                comment: "是否含處理步驟資訊；舊版寫入的紀錄為 0，不列入快取、備援與護欄統計");

            migrationBuilder.AddColumn<bool>(
                name: "IsTruncated",
                schema: "agw",
                table: "UsageRecords",
                type: "bit",
                nullable: false,
                defaultValue: false,
                comment: "回應是否因輸出上限而被截斷");

            migrationBuilder.AddColumn<int>(
                name: "ModelErrorHits",
                schema: "agw",
                table: "UsageRecords",
                type: "int",
                nullable: false,
                defaultValue: 0,
                comment: "連線失敗或模型服務 5xx 次數（含重試後成功者）");

            migrationBuilder.AddColumn<int>(
                name: "NodeSwitches",
                schema: "agw",
                table: "UsageRecords",
                type: "int",
                nullable: false,
                defaultValue: 0,
                comment: "更換算力節點次數");

            migrationBuilder.AddColumn<int>(
                name: "PiiMasked",
                schema: "agw",
                table: "UsageRecords",
                type: "int",
                nullable: false,
                defaultValue: 0,
                comment: "遮罩的個資與憑證筆數");

            migrationBuilder.AddColumn<int>(
                name: "RateLimitHits",
                schema: "agw",
                table: "UsageRecords",
                type: "int",
                nullable: false,
                defaultValue: 0,
                comment: "上游回應 429 的次數（含重試後成功者）");

            migrationBuilder.AddColumn<int>(
                name: "Retries",
                schema: "agw",
                table: "UsageRecords",
                type: "int",
                nullable: false,
                defaultValue: 0,
                comment: "重試次數");

            migrationBuilder.AddColumn<decimal>(
                name: "SavedCost",
                schema: "agw",
                table: "UsageRecords",
                type: "decimal(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m,
                comment: "命中快取省下的成本");

            migrationBuilder.AddColumn<int>(
                name: "SavedMs",
                schema: "agw",
                table: "UsageRecords",
                type: "int",
                nullable: false,
                defaultValue: 0,
                comment: "命中快取省下的時間（毫秒）");

            migrationBuilder.AddColumn<long>(
                name: "SavedTokens",
                schema: "agw",
                table: "UsageRecords",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                comment: "命中快取省下的 Token");

            migrationBuilder.AddColumn<int>(
                name: "TimeoutHits",
                schema: "agw",
                table: "UsageRecords",
                type: "int",
                nullable: false,
                defaultValue: 0,
                comment: "逾時次數（含重試後成功者）");

            migrationBuilder.AddColumn<int>(
                name: "ToolCalls",
                schema: "agw",
                table: "UsageRecords",
                type: "int",
                nullable: false,
                defaultValue: 0,
                comment: "工具呼叫次數");

            migrationBuilder.CreateTable(
                name: "GatewaySettings",
                schema: "agw",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    RoutingStrategy = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true, comment: "路由策略"),
                    FallbackQueueWaitSeconds = table.Column<int>(type: "int", nullable: true, comment: "有備援目標時，地端最多排隊秒數"),
                    BreakerMinimumFailures = table.Column<int>(type: "int", nullable: true, comment: "觸發斷路的最少呼叫數"),
                    BreakerBreakSeconds = table.Column<int>(type: "int", nullable: true, comment: "斷路後暫停秒數"),
                    GuardMode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true, comment: "提示防護模式：Off / Monitor / Block"),
                    SensitiveTerms = table.Column<string>(type: "nvarchar(max)", nullable: true, comment: "敏感詞（JSON 陣列，加密儲存）"),
                    CacheEnabled = table.Column<bool>(type: "bit", nullable: true, comment: "是否啟用語意快取"),
                    CacheSimilarityThreshold = table.Column<double>(type: "float", nullable: true, comment: "語意相似度門檻"),
                    CacheTtlMinutes = table.Column<int>(type: "int", nullable: true, comment: "快取保存分鐘數"),
                    UsageRetentionDays = table.Column<int>(type: "int", nullable: true, comment: "用量紀錄保留天數"),
                    TraceRetentionDays = table.Column<int>(type: "int", nullable: true, comment: "追蹤步驟保留天數"),
                    CreatedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, comment: "建立者"),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "建立時間 (UTC)"),
                    UpdatedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true, comment: "最後修改者"),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true, comment: "最後修改時間 (UTC)"),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GatewaySettings", x => x.Id);
                },
                comment: "管理者覆寫的 AI 閘道參數；空值代表沿用設定檔");

            migrationBuilder.CreateTable(
                name: "TraceSteps",
                schema: "agw",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UsageRecordId = table.Column<long>(type: "bigint", nullable: false, comment: "所屬用量紀錄"),
                    Sequence = table.Column<int>(type: "int", nullable: false, comment: "順序"),
                    Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, comment: "步驟種類"),
                    Name = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, comment: "節點、目標、工具名稱或類別代碼"),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false, comment: "結果"),
                    StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, comment: "開始時間 (UTC)"),
                    DurationMs = table.Column<int>(type: "int", nullable: false, comment: "耗時（毫秒）"),
                    Count = table.Column<int>(type: "int", nullable: false, comment: "遮罩筆數或第幾次嘗試"),
                    ErrorKind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true, comment: "失敗原因分類")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TraceSteps", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TraceSteps_UsageRecords_UsageRecordId",
                        column: x => x.UsageRecordId,
                        principalSchema: "agw",
                        principalTable: "UsageRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                },
                comment: "每次 AI 呼叫經過的處理步驟；只含名稱、類別、數量與耗時，不含任何內容");

            migrationBuilder.CreateIndex(
                name: "IX_UsageRecords_TraceId",
                schema: "agw",
                table: "UsageRecords",
                column: "TraceId");

            migrationBuilder.CreateIndex(
                name: "IX_TraceSteps_StartedAtUtc",
                schema: "agw",
                table: "TraceSteps",
                column: "StartedAtUtc")
                .Annotation("SqlServer:Include", new[] { "Kind", "Name", "Status", "Count" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceSteps_UsageRecordId",
                schema: "agw",
                table: "TraceSteps",
                column: "UsageRecordId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GatewaySettings",
                schema: "agw");

            migrationBuilder.DropTable(
                name: "TraceSteps",
                schema: "agw");

            migrationBuilder.DropIndex(
                name: "IX_UsageRecords_TraceId",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "CacheResult",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "ErrorKind",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "Fallbacks",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "GuardHits",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "HasDetail",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "IsTruncated",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "ModelErrorHits",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "NodeSwitches",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "PiiMasked",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "RateLimitHits",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "Retries",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "SavedCost",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "SavedMs",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "SavedTokens",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "TimeoutHits",
                schema: "agw",
                table: "UsageRecords");

            migrationBuilder.DropColumn(
                name: "ToolCalls",
                schema: "agw",
                table: "UsageRecords");
        }
    }
}
