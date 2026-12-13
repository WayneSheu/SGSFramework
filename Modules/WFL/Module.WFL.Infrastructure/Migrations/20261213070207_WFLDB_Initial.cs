using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.WFL.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WFLDB_Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "wf");

            migrationBuilder.CreateTable(
                name: "ApprovalMatrix",
                schema: "wf",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BusinessType = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    OrganizationId = table.Column<int>(type: "int", nullable: true),
                    MinAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    MaxAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    RequiredJobLevel = table.Column<int>(type: "int", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApprovalMatrix", x => x.Id);
                    table.CheckConstraint("CK_ApprovalMatrix_Range", "[MinAmount] >= 0 AND ([MaxAmount] IS NULL OR [MaxAmount] > [MinAmount])");
                });

            migrationBuilder.CreateTable(
                name: "DeptManagers",
                schema: "wf",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<int>(type: "int", nullable: false),
                    ManagerUserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ManagerName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeptManagers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OutboxMessages",
                schema: "wf",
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
                name: "UserJobLevels",
                schema: "wf",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    UserName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    JobLevel = table.Column<int>(type: "int", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserJobLevels", x => x.UserId);
                });

            migrationBuilder.CreateTable(
                name: "UserProxies",
                schema: "wf",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PrincipalUserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    PrincipalName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    ProxyUserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ProxyName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    ScopeModule = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    StartAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EndAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserProxies", x => x.Id);
                    table.CheckConstraint("CK_UserProxies_Period", "[EndAtUtc] > [StartAtUtc] AND [PrincipalUserId] <> [ProxyUserId]");
                });

            migrationBuilder.CreateTable(
                name: "WorkflowDefinitions",
                schema: "wf",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DefinitionKey = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    BusinessModule = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    DefinitionJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ChangeNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    SubmittedById = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    SubmittedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    SubmittedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReviewedById = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    ReviewedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    ReviewedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReviewComment = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    PublishedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkflowDefinitions", x => x.Id);
                    table.CheckConstraint("CK_WorkflowDefinitions_Json", "ISJSON([DefinitionJson]) = 1");
                });

            migrationBuilder.CreateTable(
                name: "WorkflowProcess",
                schema: "wf",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DefinitionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DefinitionKey = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    DefinitionVersion = table.Column<int>(type: "int", nullable: false),
                    BusinessModule = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    BusinessKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    BusinessUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    InitiatorUserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    InitiatorName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    CurrentNodeId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    VariablesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    StepCount = table.Column<int>(type: "int", nullable: false),
                    FinalComment = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    DecidedByUserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    DecidedByName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CompletedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkflowProcess", x => x.Id);
                    table.CheckConstraint("CK_WorkflowProcess_Variables", "ISJSON([VariablesJson]) = 1");
                    table.ForeignKey(
                        name: "FK_WorkflowProcess_WorkflowDefinitions_DefinitionId",
                        column: x => x.DefinitionId,
                        principalSchema: "wf",
                        principalTable: "WorkflowDefinitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ApprovalSteps",
                schema: "wf",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StepOrder = table.Column<int>(type: "int", nullable: false),
                    NodeId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    StepName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    SignMode = table.Column<byte>(type: "tinyint", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CompletedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApprovalSteps", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ApprovalSteps_WorkflowProcess_ProcessId",
                        column: x => x.ProcessId,
                        principalSchema: "wf",
                        principalTable: "WorkflowProcess",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkflowTimeline",
                schema: "wf",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ProcessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OccurredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EventType = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    NodeId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    StepName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    ActorUserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    ActorName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    OnBehalfOfUserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    OnBehalfOfName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    Comment = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkflowTimeline", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkflowTimeline_WorkflowProcess_ProcessId",
                        column: x => x.ProcessId,
                        principalSchema: "wf",
                        principalTable: "WorkflowProcess",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ApprovalTasks",
                schema: "wf",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StepId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParentTaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TaskType = table.Column<byte>(type: "tinyint", nullable: false),
                    SequenceNo = table.Column<int>(type: "int", nullable: false),
                    AssigneeUserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    AssigneeName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    ProxyUserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    ProxyName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    Action = table.Column<byte>(type: "tinyint", nullable: false),
                    ActualUserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    ActualName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    Comment = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    DueAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CompletedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApprovalTasks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ApprovalTasks_ApprovalSteps_StepId",
                        column: x => x.StepId,
                        principalSchema: "wf",
                        principalTable: "ApprovalSteps",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ApprovalTasks_ApprovalTasks_ParentTaskId",
                        column: x => x.ParentTaskId,
                        principalSchema: "wf",
                        principalTable: "ApprovalTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalMatrix_BusinessType_OrganizationId_MinAmount",
                schema: "wf",
                table: "ApprovalMatrix",
                columns: new[] { "BusinessType", "OrganizationId", "MinAmount" });

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalSteps_ProcessId_StepOrder",
                schema: "wf",
                table: "ApprovalSteps",
                columns: new[] { "ProcessId", "StepOrder" },
                unique: true)
                .Annotation("SqlServer:Include", new[] { "NodeId", "Status", "SignMode" });

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalTasks_Inbox",
                schema: "wf",
                table: "ApprovalTasks",
                columns: new[] { "AssigneeUserId", "Action" })
                .Annotation("SqlServer:Include", new[] { "StepId", "TaskType", "DueAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalTasks_ParentTaskId",
                schema: "wf",
                table: "ApprovalTasks",
                column: "ParentTaskId");

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalTasks_ProcessId",
                schema: "wf",
                table: "ApprovalTasks",
                column: "ProcessId");

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalTasks_ProxyInbox",
                schema: "wf",
                table: "ApprovalTasks",
                columns: new[] { "ProxyUserId", "Action" },
                filter: "[ProxyUserId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalTasks_StepId_TaskType_SequenceNo",
                schema: "wf",
                table: "ApprovalTasks",
                columns: new[] { "StepId", "TaskType", "SequenceNo" });

            migrationBuilder.CreateIndex(
                name: "IX_DeptManagers_ManagerUserId",
                schema: "wf",
                table: "DeptManagers",
                column: "ManagerUserId");

            migrationBuilder.CreateIndex(
                name: "IX_DeptManagers_OrganizationId",
                schema: "wf",
                table: "DeptManagers",
                column: "OrganizationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserProxies_Lookup",
                schema: "wf",
                table: "UserProxies",
                columns: new[] { "PrincipalUserId", "IsActive", "StartAtUtc", "EndAtUtc" })
                .Annotation("SqlServer:Include", new[] { "ProxyUserId", "ScopeModule" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkflowDefinitions_DefinitionKey_Version",
                schema: "wf",
                table: "WorkflowDefinitions",
                columns: new[] { "DefinitionKey", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_WorkflowDefinitions_Published",
                schema: "wf",
                table: "WorkflowDefinitions",
                column: "DefinitionKey",
                unique: true,
                filter: "[Status] = 2");

            migrationBuilder.CreateIndex(
                name: "IX_WorkflowProcess_BusinessModule_BusinessKey_CreatedAtUtc",
                schema: "wf",
                table: "WorkflowProcess",
                columns: new[] { "BusinessModule", "BusinessKey", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkflowProcess_DefinitionId",
                schema: "wf",
                table: "WorkflowProcess",
                column: "DefinitionId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkflowProcess_InitiatorUserId_Status",
                schema: "wf",
                table: "WorkflowProcess",
                columns: new[] { "InitiatorUserId", "Status" })
                .Annotation("SqlServer:Include", new[] { "BusinessKey", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "UQ_WorkflowProcess_BusinessKey_Active",
                schema: "wf",
                table: "WorkflowProcess",
                columns: new[] { "BusinessModule", "BusinessKey" },
                unique: true,
                filter: "[Status] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_WorkflowTimeline_ProcessId_OccurredAtUtc",
                schema: "wf",
                table: "WorkflowTimeline",
                columns: new[] { "ProcessId", "OccurredAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ApprovalMatrix",
                schema: "wf");

            migrationBuilder.DropTable(
                name: "ApprovalTasks",
                schema: "wf");

            migrationBuilder.DropTable(
                name: "DeptManagers",
                schema: "wf");

            migrationBuilder.DropTable(
                name: "OutboxMessages",
                schema: "wf");

            migrationBuilder.DropTable(
                name: "UserJobLevels",
                schema: "wf");

            migrationBuilder.DropTable(
                name: "UserProxies",
                schema: "wf");

            migrationBuilder.DropTable(
                name: "WorkflowTimeline",
                schema: "wf");

            migrationBuilder.DropTable(
                name: "ApprovalSteps",
                schema: "wf");

            migrationBuilder.DropTable(
                name: "WorkflowProcess",
                schema: "wf");

            migrationBuilder.DropTable(
                name: "WorkflowDefinitions",
                schema: "wf");
        }
    }
}
