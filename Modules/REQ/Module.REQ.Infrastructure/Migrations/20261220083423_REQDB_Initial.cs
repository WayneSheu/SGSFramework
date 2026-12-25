using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.REQ.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class REQDB_Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "req");

            migrationBuilder.CreateTable(
                name: "AiJobs",
                schema: "req",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequirementDocId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Kind = table.Column<byte>(type: "tinyint", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    InputHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    ParametersJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    RequestedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CompletedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Model = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    Error = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    ResultSummary = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    ResultJson = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiJobs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Artifacts",
                schema: "req",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequirementDocId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<byte>(type: "tinyint", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Content = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    DocumentRevision = table.Column<int>(type: "int", nullable: false),
                    IsAiGenerated = table.Column<bool>(type: "bit", nullable: false),
                    SelfCorrections = table.Column<int>(type: "int", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Artifacts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OutboxMessages",
                schema: "req",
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
                name: "Pushes",
                schema: "req",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BaselineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Target = table.Column<byte>(type: "tinyint", nullable: false),
                    TargetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ResultJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Error = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    RequestedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CompletedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Pushes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RequirementAuditHistories",
                schema: "req",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RequirementDocId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Action = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Actor = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    BeforeHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: true),
                    AfterHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: true),
                    SnapshotDiffJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TraceId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    OccurredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequirementAuditHistories", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RequirementBaselines",
                schema: "req",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequirementDocId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BaselineVersion = table.Column<int>(type: "int", nullable: false),
                    DocumentRevision = table.Column<int>(type: "int", nullable: false),
                    WorkflowProcessId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CanonicalPayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Sha256Hash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    ApprovalsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    FrozenBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    FrozenAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SupersedesBaselineId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    VectorWorkspace = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    VectorSyncStatus = table.Column<byte>(type: "tinyint", nullable: false),
                    VectorDocId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    VectorSyncAttempts = table.Column<int>(type: "int", nullable: false),
                    VectorSyncError = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    AttachmentPdfFileId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequirementBaselines", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RequirementDocuments",
                schema: "req",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DocumentNo = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    CustomerName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OpportunityId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SourceMeetingId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SourceFileId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SourceFileName = table.Column<string>(type: "nvarchar(260)", maxLength: 260, nullable: true),
                    SchemaVersion = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    DeploymentMode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    CurrentRevision = table.Column<int>(type: "int", nullable: false),
                    DataJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ActiveBaselineId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SubmittedHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: true),
                    SubmittedRevision = table.Column<int>(type: "int", nullable: true),
                    SubmittedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SubmittedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    WorkflowProcessId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReviewersJson = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    OwnerUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequirementDocuments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RequirementSignoffs",
                schema: "req",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequirementDocId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContentHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    Role = table.Column<byte>(type: "tinyint", nullable: false),
                    Decision = table.Column<byte>(type: "tinyint", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Comment = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    SignedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequirementSignoffs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ScopeCreepFindings",
                schema: "req",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequirementDocId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BaselineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceKind = table.Column<byte>(type: "tinyint", nullable: false),
                    SourceRef = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    Excerpt = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    MatchedItemCodes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Verdict = table.Column<byte>(type: "tinyint", nullable: false),
                    Confidence = table.Column<byte>(type: "tinyint", nullable: false),
                    Rationale = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    Disposition = table.Column<byte>(type: "tinyint", nullable: false),
                    ChangeRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ChangeRequestNo = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScopeCreepFindings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RequirementClarifications",
                schema: "req",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequirementDocId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequirementItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TargetDimension = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    QuestionText = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    ScenarioOptionsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    DefaultQuoteAssumption = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    SelectedOption = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                    ClientReply = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ResolutionStatus = table.Column<byte>(type: "tinyint", nullable: false),
                    IsAiGenerated = table.Column<bool>(type: "bit", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequirementClarifications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RequirementClarifications_RequirementDocuments_RequirementDocId",
                        column: x => x.RequirementDocId,
                        principalSchema: "req",
                        principalTable: "RequirementDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RequirementItems",
                schema: "req",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequirementDocId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ItemCode = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Category = table.Column<byte>(type: "tinyint", nullable: false),
                    MoscowPriority = table.Column<byte>(type: "tinyint", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    AmbiguityScore = table.Column<byte>(type: "tinyint", nullable: false),
                    SourceRef = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    IsAiGenerated = table.Column<bool>(type: "bit", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    OptimisticDays = table.Column<decimal>(type: "decimal(9,2)", precision: 9, scale: 2, nullable: true),
                    MostLikelyDays = table.Column<decimal>(type: "decimal(9,2)", precision: 9, scale: 2, nullable: true),
                    PessimisticDays = table.Column<decimal>(type: "decimal(9,2)", precision: 9, scale: 2, nullable: true),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequirementItems", x => x.Id);
                    table.CheckConstraint("CK_RequirementItems_AmbiguityScore", "[AmbiguityScore] BETWEEN 1 AND 5");
                    table.ForeignKey(
                        name: "FK_RequirementItems_RequirementDocuments_RequirementDocId",
                        column: x => x.RequirementDocId,
                        principalSchema: "req",
                        principalTable: "RequirementDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiJobs_RequestedByUserId_IdempotencyKey",
                schema: "req",
                table: "AiJobs",
                columns: new[] { "RequestedByUserId", "IdempotencyKey" },
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AiJobs_RequirementDocId_RequestedAtUtc",
                schema: "req",
                table: "AiJobs",
                columns: new[] { "RequirementDocId", "RequestedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AiJobs_Status",
                schema: "req",
                table: "AiJobs",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Artifacts_RequirementDocId_Kind",
                schema: "req",
                table: "Artifacts",
                columns: new[] { "RequirementDocId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_Pushes_BaselineId_Target",
                schema: "req",
                table: "Pushes",
                columns: new[] { "BaselineId", "Target" });

            migrationBuilder.CreateIndex(
                name: "IX_RequirementAuditHistories_RequirementDocId_OccurredAtUtc",
                schema: "req",
                table: "RequirementAuditHistories",
                columns: new[] { "RequirementDocId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_RequirementBaselines_RequirementDocId_BaselineVersion",
                schema: "req",
                table: "RequirementBaselines",
                columns: new[] { "RequirementDocId", "BaselineVersion" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RequirementBaselines_VectorSyncStatus",
                schema: "req",
                table: "RequirementBaselines",
                column: "VectorSyncStatus");

            migrationBuilder.CreateIndex(
                name: "UQ_RequirementBaselines_Sha256Hash",
                schema: "req",
                table: "RequirementBaselines",
                column: "Sha256Hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Clarifications_Doc_Status",
                schema: "req",
                table: "RequirementClarifications",
                columns: new[] { "RequirementDocId", "ResolutionStatus" });

            migrationBuilder.CreateIndex(
                name: "IX_RequirementDocuments_ProjectId",
                schema: "req",
                table: "RequirementDocuments",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_RequirementDocuments_Status",
                schema: "req",
                table: "RequirementDocuments",
                columns: new[] { "Status", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "UQ_RequirementDocuments_DocumentNo",
                schema: "req",
                table: "RequirementDocuments",
                column: "DocumentNo",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RequirementItems_AmbiguityScore",
                schema: "req",
                table: "RequirementItems",
                columns: new[] { "RequirementDocId", "AmbiguityScore" });

            migrationBuilder.CreateIndex(
                name: "IX_RequirementItems_RequirementDocId_ItemCode",
                schema: "req",
                table: "RequirementItems",
                columns: new[] { "RequirementDocId", "ItemCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RequirementSignoffs_RequirementDocId_ContentHash_Role",
                schema: "req",
                table: "RequirementSignoffs",
                columns: new[] { "RequirementDocId", "ContentHash", "Role" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScopeCreepFindings_RequirementDocId_Disposition",
                schema: "req",
                table: "ScopeCreepFindings",
                columns: new[] { "RequirementDocId", "Disposition" });

            // ── 防竄改：稽核軌跡 Append-only；凍結基準的快照欄位不可修改、不可刪除（僅允許更新向量同步與 PDF 附件欄位） ──
            // 組態已宣告 HasTrigger，EF 寫入這兩張表時不使用 OUTPUT 子句
            migrationBuilder.Sql(@"
CREATE TRIGGER [req].[TR_RequirementAuditHistories_AppendOnly]
ON [req].[RequirementAuditHistories]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51001, N'REQ 稽核軌跡為 Append-only，不可修改或刪除。', 1;
END");

            migrationBuilder.Sql(@"
CREATE TRIGGER [req].[TR_RequirementBaselines_Immutable]
ON [req].[RequirementBaselines]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM inserted)
        THROW 51002, N'凍結基準不可刪除。', 1;
    IF UPDATE([RequirementDocId]) OR UPDATE([BaselineVersion]) OR UPDATE([DocumentRevision]) OR UPDATE([WorkflowProcessId])
       OR UPDATE([CanonicalPayloadJson]) OR UPDATE([Sha256Hash]) OR UPDATE([ApprovalsJson])
       OR UPDATE([FrozenBy]) OR UPDATE([FrozenAtUtc]) OR UPDATE([SupersedesBaselineId])
        THROW 51003, N'凍結基準的快照內容不可修改。', 1;
END");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [req].[TR_RequirementBaselines_Immutable]");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [req].[TR_RequirementAuditHistories_AppendOnly]");

            migrationBuilder.DropTable(
                name: "AiJobs",
                schema: "req");

            migrationBuilder.DropTable(
                name: "Artifacts",
                schema: "req");

            migrationBuilder.DropTable(
                name: "OutboxMessages",
                schema: "req");

            migrationBuilder.DropTable(
                name: "Pushes",
                schema: "req");

            migrationBuilder.DropTable(
                name: "RequirementAuditHistories",
                schema: "req");

            migrationBuilder.DropTable(
                name: "RequirementBaselines",
                schema: "req");

            migrationBuilder.DropTable(
                name: "RequirementClarifications",
                schema: "req");

            migrationBuilder.DropTable(
                name: "RequirementItems",
                schema: "req");

            migrationBuilder.DropTable(
                name: "RequirementSignoffs",
                schema: "req");

            migrationBuilder.DropTable(
                name: "ScopeCreepFindings",
                schema: "req");

            migrationBuilder.DropTable(
                name: "RequirementDocuments",
                schema: "req");
        }
    }
}
