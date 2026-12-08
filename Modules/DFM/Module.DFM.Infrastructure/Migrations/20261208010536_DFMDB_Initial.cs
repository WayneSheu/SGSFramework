using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.DFM.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DFMDB_Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "dfm");

            migrationBuilder.CreateTable(
                name: "FormDefinitions",
                schema: "dfm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, comment: "表單代碼（唯一）"),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    CategoryCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true, comment: "分類代碼"),
                    AllowedRoles = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true, comment: "可填寫角色（逗號分隔；空白代表具 DFM.SUBMISSION.FILL 者皆可）"),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    PublishedVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true, comment: "目前生效（已發佈）版本"),
                    PublishedVersionNumber = table.Column<int>(type: "int", nullable: true),
                    LatestVersionNumber = table.Column<int>(type: "int", nullable: false, comment: "已使用的最大版本號"),
                    DocNoPrefix = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false, comment: "單號前綴（R-09）"),
                    DocNoDateFormat = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true, comment: "單號日期格式，例如 yyyyMMdd；空白代表不含日期"),
                    DocNoSeqDigits = table.Column<int>(type: "int", nullable: false, comment: "單號流水號位數"),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FormDefinitions", x => x.Id);
                },
                comment: "動態表單主檔");

            migrationBuilder.CreateTable(
                name: "FormDocumentSequences",
                schema: "dfm",
                columns: table => new
                {
                    FormDefinitionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Period = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false, comment: "期間鍵（依日期格式產生；不含日期時為 ALL）"),
                    LastValue = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FormDocumentSequences", x => new { x.FormDefinitionId, x.Period });
                },
                comment: "動態表單單號流水號");

            migrationBuilder.CreateTable(
                name: "FormTemplates",
                schema: "dfm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    CategoryCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    BuilderJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FormTemplates", x => x.Id);
                },
                comment: "動態表單範本");

            migrationBuilder.CreateTable(
                name: "LookupItems",
                schema: "dfm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ListCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, comment: "清單代碼"),
                    ParentValue = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true, comment: "上層選項值（級聯用；null 代表第一層）"),
                    Value = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Label = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LookupItems", x => x.Id);
                },
                comment: "動態表單下拉選項清單");

            migrationBuilder.CreateTable(
                name: "OutboxMessages",
                schema: "dfm",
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
                name: "FormVersions",
                schema: "dfm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FormDefinitionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    BuilderJson = table.Column<string>(type: "nvarchar(max)", nullable: false, comment: "設計器模型 JSON（無損二次編輯）"),
                    SchemaJson = table.Column<string>(type: "nvarchar(max)", nullable: true, comment: "執行期 Schema JSON（送審時由伺服器編譯）"),
                    SchemaHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true, comment: "SchemaJson 的 SHA-256"),
                    ChangeNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true, comment: "版本說明"),
                    SubmittedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    SubmittedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReviewedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    ReviewedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReviewComment = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    PublishedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FormVersions", x => x.Id);
                    table.CheckConstraint("CK_FormVersions_SchemaJson", "[SchemaJson] IS NULL OR ISJSON([SchemaJson]) = 1");
                    table.ForeignKey(
                        name: "FK_FormVersions_FormDefinitions_FormDefinitionId",
                        column: x => x.FormDefinitionId,
                        principalSchema: "dfm",
                        principalTable: "FormDefinitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                },
                comment: "動態表單版本（不可變快照）");

            migrationBuilder.CreateTable(
                name: "FormSubmissions",
                schema: "dfm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FormDefinitionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FormVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FormCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, comment: "表單代碼（冗餘，便於查詢）"),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    DocumentNo = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true, comment: "單號（送出時產生）"),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    DataJson = table.Column<string>(type: "nvarchar(max)", nullable: false, comment: "表單資料 JSON（含 *_label 選項快照）"),
                    OwnerId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, comment: "填寫人使用者 Id"),
                    OwnerName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    SubmittedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    VoidReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    VoidedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    VoidedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FormSubmissions", x => x.Id);
                    table.CheckConstraint("CK_FormSubmissions_DataJson", "ISJSON([DataJson]) = 1");
                    table.ForeignKey(
                        name: "FK_FormSubmissions_FormDefinitions_FormDefinitionId",
                        column: x => x.FormDefinitionId,
                        principalSchema: "dfm",
                        principalTable: "FormDefinitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FormSubmissions_FormVersions_FormVersionId",
                        column: x => x.FormVersionId,
                        principalSchema: "dfm",
                        principalTable: "FormVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                },
                comment: "動態表單填寫紀錄");

            migrationBuilder.CreateTable(
                name: "FormSubmissionHistory",
                schema: "dfm",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Action = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false, comment: "Create / SaveDraft / Submit / Void"),
                    Actor = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    AtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    BeforeJson = table.Column<string>(type: "nvarchar(max)", nullable: true, comment: "異動前資料 JSON"),
                    AfterJson = table.Column<string>(type: "nvarchar(max)", nullable: true, comment: "異動後資料 JSON"),
                    ChangedFields = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true, comment: "異動欄位清單（逗號分隔）"),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FormSubmissionHistory", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FormSubmissionHistory_FormSubmissions_SubmissionId",
                        column: x => x.SubmissionId,
                        principalSchema: "dfm",
                        principalTable: "FormSubmissions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                },
                comment: "動態表單填寫異動軌跡");

            migrationBuilder.CreateTable(
                name: "FormSubmissionIndex",
                schema: "dfm",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FormDefinitionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FieldKey = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    StringValue = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: true),
                    NumberValue = table.Column<decimal>(type: "decimal(38,10)", precision: 38, scale: 10, nullable: true),
                    DateValue = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FormSubmissionIndex", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FormSubmissionIndex_FormSubmissions_SubmissionId",
                        column: x => x.SubmissionId,
                        principalSchema: "dfm",
                        principalTable: "FormSubmissions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                },
                comment: "動態表單查詢索引");

            migrationBuilder.CreateIndex(
                name: "IX_FormDefinitions_Code",
                schema: "dfm",
                table: "FormDefinitions",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FormDefinitions_IsEnabled_CategoryCode",
                schema: "dfm",
                table: "FormDefinitions",
                columns: new[] { "IsEnabled", "CategoryCode" });

            migrationBuilder.CreateIndex(
                name: "IX_FormSubmissionHistory_SubmissionId_AtUtc",
                schema: "dfm",
                table: "FormSubmissionHistory",
                columns: new[] { "SubmissionId", "AtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_FormSubmissionIndex_FormDefinitionId_FieldKey_DateValue",
                schema: "dfm",
                table: "FormSubmissionIndex",
                columns: new[] { "FormDefinitionId", "FieldKey", "DateValue" });

            migrationBuilder.CreateIndex(
                name: "IX_FormSubmissionIndex_FormDefinitionId_FieldKey_NumberValue",
                schema: "dfm",
                table: "FormSubmissionIndex",
                columns: new[] { "FormDefinitionId", "FieldKey", "NumberValue" });

            migrationBuilder.CreateIndex(
                name: "IX_FormSubmissionIndex_FormDefinitionId_FieldKey_StringValue",
                schema: "dfm",
                table: "FormSubmissionIndex",
                columns: new[] { "FormDefinitionId", "FieldKey", "StringValue" });

            migrationBuilder.CreateIndex(
                name: "IX_FormSubmissionIndex_SubmissionId",
                schema: "dfm",
                table: "FormSubmissionIndex",
                column: "SubmissionId");

            migrationBuilder.CreateIndex(
                name: "IX_FormSubmissions_DocumentNo",
                schema: "dfm",
                table: "FormSubmissions",
                column: "DocumentNo",
                unique: true,
                filter: "[DocumentNo] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FormSubmissions_FormDefinitionId_Status_SubmittedAtUtc",
                schema: "dfm",
                table: "FormSubmissions",
                columns: new[] { "FormDefinitionId", "Status", "SubmittedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_FormSubmissions_FormVersionId",
                schema: "dfm",
                table: "FormSubmissions",
                column: "FormVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_FormSubmissions_OwnerId_Status",
                schema: "dfm",
                table: "FormSubmissions",
                columns: new[] { "OwnerId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_FormTemplates_Name",
                schema: "dfm",
                table: "FormTemplates",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FormVersions_FormDefinitionId_VersionNumber",
                schema: "dfm",
                table: "FormVersions",
                columns: new[] { "FormDefinitionId", "VersionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FormVersions_Status_SubmittedAtUtc",
                schema: "dfm",
                table: "FormVersions",
                columns: new[] { "Status", "SubmittedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_LookupItems_ListCode_IsEnabled_SortOrder",
                schema: "dfm",
                table: "LookupItems",
                columns: new[] { "ListCode", "IsEnabled", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_LookupItems_ListCode_ParentValue_Value",
                schema: "dfm",
                table: "LookupItems",
                columns: new[] { "ListCode", "ParentValue", "Value" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FormDocumentSequences",
                schema: "dfm");

            migrationBuilder.DropTable(
                name: "FormSubmissionHistory",
                schema: "dfm");

            migrationBuilder.DropTable(
                name: "FormSubmissionIndex",
                schema: "dfm");

            migrationBuilder.DropTable(
                name: "FormTemplates",
                schema: "dfm");

            migrationBuilder.DropTable(
                name: "LookupItems",
                schema: "dfm");

            migrationBuilder.DropTable(
                name: "OutboxMessages",
                schema: "dfm");

            migrationBuilder.DropTable(
                name: "FormSubmissions",
                schema: "dfm");

            migrationBuilder.DropTable(
                name: "FormVersions",
                schema: "dfm");

            migrationBuilder.DropTable(
                name: "FormDefinitions",
                schema: "dfm");
        }
    }
}
