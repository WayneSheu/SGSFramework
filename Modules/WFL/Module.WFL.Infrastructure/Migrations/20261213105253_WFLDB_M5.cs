using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.WFL.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WFLDB_M5 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "WaitUntilUtc",
                schema: "wf",
                table: "WorkflowProcess",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BranchNodeId",
                schema: "wf",
                table: "ApprovalSteps",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "WaitUntilUtc",
                schema: "wf",
                table: "WorkflowProcess");

            migrationBuilder.DropColumn(
                name: "BranchNodeId",
                schema: "wf",
                table: "ApprovalSteps");
        }
    }
}
