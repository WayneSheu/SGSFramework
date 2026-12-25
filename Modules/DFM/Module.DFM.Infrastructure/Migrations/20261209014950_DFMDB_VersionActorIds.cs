using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.DFM.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DFMDB_VersionActorIds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ReviewedById",
                schema: "dfm",
                table: "FormVersions",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true,
                comment: "審核者使用者 Id");

            migrationBuilder.AddColumn<string>(
                name: "SubmittedById",
                schema: "dfm",
                table: "FormVersions",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true,
                comment: "送審者使用者 Id（職責分離以 Id 比對；舊資料為 null 時退回以名稱比對）");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ReviewedById",
                schema: "dfm",
                table: "FormVersions");

            migrationBuilder.DropColumn(
                name: "SubmittedById",
                schema: "dfm",
                table: "FormVersions");
        }
    }
}
