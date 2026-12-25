using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SGS.Modules.PMS.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PMSDB_CoopItemOwnerContact : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ClientContactEmail",
                schema: "pms",
                table: "ContractCoopItems",
                type: "nvarchar(max)",
                nullable: true,
                comment: "甲方窗口 Email");

            migrationBuilder.AddColumn<string>(
                name: "ClientContactName",
                schema: "pms",
                table: "ContractCoopItems",
                type: "nvarchar(max)",
                nullable: true,
                comment: "甲方窗口姓名");

            migrationBuilder.AddColumn<string>(
                name: "OwnerName",
                schema: "pms",
                table: "ContractCoopItems",
                type: "nvarchar(max)",
                nullable: true,
                comment: "乙方負責人（姓名，自由文字）");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ClientContactEmail",
                schema: "pms",
                table: "ContractCoopItems");

            migrationBuilder.DropColumn(
                name: "ClientContactName",
                schema: "pms",
                table: "ContractCoopItems");

            migrationBuilder.DropColumn(
                name: "OwnerName",
                schema: "pms",
                table: "ContractCoopItems");
        }
    }
}
