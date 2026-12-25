using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.HLT.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddProbeStateLastAlerted : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastAlertedAtUtc",
                schema: "hlt",
                table: "ProbeStates",
                type: "datetimeoffset",
                nullable: true,
                comment: "最後一次發出告警（含提醒）的時間 (UTC)，供持續異常的定時提醒使用");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastAlertedAtUtc",
                schema: "hlt",
                table: "ProbeStates");
        }
    }
}
