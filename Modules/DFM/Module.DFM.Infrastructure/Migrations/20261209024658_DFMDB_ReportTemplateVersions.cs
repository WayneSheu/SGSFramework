using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.DFM.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DFMDB_ReportTemplateVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "VersionCreatedBy",
                schema: "dfm",
                table: "FormReportTemplates",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "VersionEffectiveFromUtc",
                schema: "dfm",
                table: "FormReportTemplates",
                type: "datetimeoffset",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<string>(
                name: "VersionNote",
                schema: "dfm",
                table: "FormReportTemplates",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "VersionNumber",
                schema: "dfm",
                table: "FormReportTemplates",
                type: "int",
                nullable: false,
                defaultValue: 1); // 既有版型視為第 1 版

            // 既有版型的生效時間以建立時間為準
            migrationBuilder.Sql("UPDATE [dfm].[FormReportTemplates] SET [VersionEffectiveFromUtc] = [CreatedAtUtc]");

            migrationBuilder.CreateTable(
                name: "FormReportTemplateVersions",
                schema: "dfm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TemplateId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(260)", maxLength: 260, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Content = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    EffectiveFromUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SupersededAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FormReportTemplateVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FormReportTemplateVersions_FormReportTemplates_TemplateId",
                        column: x => x.TemplateId,
                        principalSchema: "dfm",
                        principalTable: "FormReportTemplates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                },
                comment: "動態表單報告版型歷史版本");

            migrationBuilder.CreateIndex(
                name: "IX_FormReportTemplateVersions_TemplateId_VersionNumber",
                schema: "dfm",
                table: "FormReportTemplateVersions",
                columns: new[] { "TemplateId", "VersionNumber" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FormReportTemplateVersions",
                schema: "dfm");

            migrationBuilder.DropColumn(
                name: "VersionCreatedBy",
                schema: "dfm",
                table: "FormReportTemplates");

            migrationBuilder.DropColumn(
                name: "VersionEffectiveFromUtc",
                schema: "dfm",
                table: "FormReportTemplates");

            migrationBuilder.DropColumn(
                name: "VersionNote",
                schema: "dfm",
                table: "FormReportTemplates");

            migrationBuilder.DropColumn(
                name: "VersionNumber",
                schema: "dfm",
                table: "FormReportTemplates");
        }
    }
}
