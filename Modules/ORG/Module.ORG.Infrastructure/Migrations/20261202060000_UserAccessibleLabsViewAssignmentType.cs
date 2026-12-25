using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SGS.Modules.ORG.Infrastructure.Dbcontexts;

#nullable disable

namespace SGS.Modules.ORG.Infrastructure.Migrations
{
    /// <summary>
    /// 使用者可存取實驗室檢視表：
    /// 1) 輸出歸屬類別 (AssignmentType：0=主要、1=兼任、2=支援) 與生效 / 失效日期，供「切換實驗室」標示類別與期間；
    /// 2) 僅回傳「目前有效」的歸屬（生效日 ≤ 現在 ≤ 失效日或無失效日）：支援期間尚未開始或已到期者，不得出現在可存取清單，
    ///    也不得通過 IsInUserScopeAsync 等以此檢視表為依據的範圍檢查。
    /// 檢視表以 CREATE OR ALTER 重建，可重複執行。
    /// </summary>
    [DbContext(typeof(ORGDbContext))]
    [Migration("20261202060000_UserAccessibleLabsViewAssignmentType")]
    public partial class UserAccessibleLabsViewAssignmentType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
    CREATE OR ALTER VIEW [org].[vw_UserAccessibleLabs] AS
    WITH Level1Orgs AS (
        SELECT
            Id,
            TenantLabId,
            Code,
            Name,
            NodePath
        FROM [org].[Organization] WITH (NOLOCK)
        WHERE Level = 1 AND IsActive = 1 AND IsDeleted = 0
    )
    SELECT
        ul.UserId,
        lab.Id AS LabId,
        lab.TenantLabId AS TenantLabId,
        lab.Code AS LabCode,
        lab.Name AS LabName,
        lab.NodePath AS Path,
        lab.Level AS HierarchyLevel,
        ul.IsPrimary,
        ISNULL(p.Id, lab.Id) AS ParentLabId,
        ISNULL(p.TenantLabId, lab.TenantLabId) AS ParentTenantLabId,
        ISNULL(p.Code, lab.Code) AS ParentLabCode,
        ISNULL(p.Name, lab.Name) AS ParentLabName,
        ul.AssignmentType,
        ul.EffectiveDate,
        ul.ExpiryDate
    FROM [core].[UserLabMappings] ul WITH (NOLOCK)
    INNER JOIN [org].[Organization] lab WITH (NOLOCK)
        ON ul.TenantLabId = lab.TenantLabId
    LEFT JOIN Level1Orgs p
        ON CAST(lab.NodePath AS hierarchyid).IsDescendantOf(CAST(p.NodePath AS hierarchyid)) = 1
    WHERE ul.IsActive = 1 AND lab.IsActive = 1 AND lab.IsDeleted = 0
      AND ul.EffectiveDate <= SYSDATETIMEOFFSET()
      AND (ul.ExpiryDate IS NULL OR ul.ExpiryDate >= SYSDATETIMEOFFSET());
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 還原為原定義（不含類別 / 日期欄位與有效期間篩選）
            migrationBuilder.Sql(@"
    CREATE OR ALTER VIEW [org].[vw_UserAccessibleLabs] AS
    WITH Level1Orgs AS (
        SELECT
            Id,
            TenantLabId,
            Code,
            Name,
            NodePath
        FROM [org].[Organization] WITH (NOLOCK)
        WHERE Level = 1 AND IsActive = 1 AND IsDeleted = 0
    )
    SELECT
        ul.UserId,
        lab.Id AS LabId,
        lab.TenantLabId AS TenantLabId,
        lab.Code AS LabCode,
        lab.Name AS LabName,
        lab.NodePath AS Path,
        lab.Level AS HierarchyLevel,
        ul.IsPrimary,
        ISNULL(p.Id, lab.Id) AS ParentLabId,
        ISNULL(p.TenantLabId, lab.TenantLabId) AS ParentTenantLabId,
        ISNULL(p.Code, lab.Code) AS ParentLabCode,
        ISNULL(p.Name, lab.Name) AS ParentLabName
    FROM [core].[UserLabMappings] ul WITH (NOLOCK)
    INNER JOIN [org].[Organization] lab WITH (NOLOCK)
        ON ul.TenantLabId = lab.TenantLabId
    LEFT JOIN Level1Orgs p
        ON CAST(lab.NodePath AS hierarchyid).IsDescendantOf(CAST(p.NodePath AS hierarchyid)) = 1
    WHERE ul.IsActive = 1 AND lab.IsActive = 1 AND lab.IsDeleted = 0;
");
        }
    }
}
