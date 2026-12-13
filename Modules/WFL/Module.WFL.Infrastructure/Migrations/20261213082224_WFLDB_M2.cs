using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.WFL.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WFLDB_M2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PreviousProcessId",
                schema: "wf",
                table: "WorkflowProcess",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ResubmitCount",
                schema: "wf",
                table: "WorkflowProcess",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EscalateAtUtc",
                schema: "wf",
                table: "ApprovalTasks",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EscalatedAtUtc",
                schema: "wf",
                table: "ApprovalTasks",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastRemindedAtUtc",
                schema: "wf",
                table: "ApprovalTasks",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextRemindAtUtc",
                schema: "wf",
                table: "ApprovalTasks",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RemindCount",
                schema: "wf",
                table: "ApprovalTasks",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "TransferredFromName",
                schema: "wf",
                table: "ApprovalTasks",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TransferredFromUserId",
                schema: "wf",
                table: "ApprovalTasks",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkflowProcess_PreviousProcessId",
                schema: "wf",
                table: "WorkflowProcess",
                column: "PreviousProcessId",
                filter: "[PreviousProcessId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalTasks_Escalate",
                schema: "wf",
                table: "ApprovalTasks",
                column: "EscalateAtUtc",
                filter: "[Action] = 0 AND [EscalateAtUtc] IS NOT NULL AND [EscalatedAtUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalTasks_NextRemind",
                schema: "wf",
                table: "ApprovalTasks",
                column: "NextRemindAtUtc",
                filter: "[Action] = 0 AND [NextRemindAtUtc] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WorkflowProcess_PreviousProcessId",
                schema: "wf",
                table: "WorkflowProcess");

            migrationBuilder.DropIndex(
                name: "IX_ApprovalTasks_Escalate",
                schema: "wf",
                table: "ApprovalTasks");

            migrationBuilder.DropIndex(
                name: "IX_ApprovalTasks_NextRemind",
                schema: "wf",
                table: "ApprovalTasks");

            migrationBuilder.DropColumn(
                name: "PreviousProcessId",
                schema: "wf",
                table: "WorkflowProcess");

            migrationBuilder.DropColumn(
                name: "ResubmitCount",
                schema: "wf",
                table: "WorkflowProcess");

            migrationBuilder.DropColumn(
                name: "EscalateAtUtc",
                schema: "wf",
                table: "ApprovalTasks");

            migrationBuilder.DropColumn(
                name: "EscalatedAtUtc",
                schema: "wf",
                table: "ApprovalTasks");

            migrationBuilder.DropColumn(
                name: "LastRemindedAtUtc",
                schema: "wf",
                table: "ApprovalTasks");

            migrationBuilder.DropColumn(
                name: "NextRemindAtUtc",
                schema: "wf",
                table: "ApprovalTasks");

            migrationBuilder.DropColumn(
                name: "RemindCount",
                schema: "wf",
                table: "ApprovalTasks");

            migrationBuilder.DropColumn(
                name: "TransferredFromName",
                schema: "wf",
                table: "ApprovalTasks");

            migrationBuilder.DropColumn(
                name: "TransferredFromUserId",
                schema: "wf",
                table: "ApprovalTasks");
        }
    }
}
