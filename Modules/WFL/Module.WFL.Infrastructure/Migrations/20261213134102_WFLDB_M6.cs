using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.WFL.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WFLDB_M6 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ParentNodeId",
                schema: "wf",
                table: "WorkflowProcess",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ParentProcessId",
                schema: "wf",
                table: "WorkflowProcess",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkflowProcess_Parent",
                schema: "wf",
                table: "WorkflowProcess",
                columns: new[] { "ParentProcessId", "ParentNodeId" },
                filter: "[ParentProcessId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WorkflowProcess_Parent",
                schema: "wf",
                table: "WorkflowProcess");

            migrationBuilder.DropColumn(
                name: "ParentNodeId",
                schema: "wf",
                table: "WorkflowProcess");

            migrationBuilder.DropColumn(
                name: "ParentProcessId",
                schema: "wf",
                table: "WorkflowProcess");
        }
    }
}
