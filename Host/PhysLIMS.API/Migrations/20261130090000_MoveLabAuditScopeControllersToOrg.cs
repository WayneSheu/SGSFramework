using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PhysLIMS.API.Dbcontexts;

#nullable disable

namespace PhysLIMS.API.Migrations
{
    /// <summary>
    /// 稽核指派（LabAuditController）與實驗室功能範圍（LabFunctionScopeController）改歸外掛模組 SGS.Modules.ORG。
    /// 僅更新資料、不改結構；規則同 MoveLogControllersToLogModule：保留 Id 與手動停用設定，位元遮罩以控制器為單位故沿用。
    /// LabFunctionScope 權限碼 SYSTEM.LABFUNCTIONSCOPE → ORG.LABFUNCTIONSCOPE（SUBSTRING(key, 8, 200) 略過 "SYSTEM."）。
    /// API 路由與選單頁面路徑不變。
    /// </summary>
    [DbContext(typeof(PhysLIMSDbContext))]
    [Migration("20261130090000_MoveLabAuditScopeControllersToOrg")]
    public partial class MoveLabAuditScopeControllersToOrg : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE r
                SET [permission_key] = N'ORG.' + SUBSTRING(r.[permission_key], 8, 200)
                FROM [core].[Role_Global_Permissions] r
                WHERE r.[permission_key] = N'SYSTEM.LABFUNCTIONSCOPE'
                  AND NOT EXISTS (SELECT 1 FROM [core].[Role_Global_Permissions] n
                                  WHERE n.[role_id] = r.[role_id] AND n.[permission_key] = N'ORG.LABFUNCTIONSCOPE');

                UPDATE [core].[AspNetRoleClaims]
                SET [ClaimValue] = N'ORG.' + SUBSTRING([ClaimValue], 8, 200)
                WHERE [ClaimType] = N'Permission' AND [ClaimValue] LIKE N'SYSTEM.LABFUNCTIONSCOPE.%';

                UPDATE [core].[PermissionMetadata]
                SET [PermissionKey] = CASE WHEN [PermissionKey] LIKE N'SYSTEM.LABFUNCTIONSCOPE.%'
                        THEN N'ORG.' + SUBSTRING([PermissionKey], 8, 200) ELSE [PermissionKey] END,
                    [ModuleName] = N'SGS.Modules.ORG', [ModuleTitle] = N'組織管理'
                WHERE [PermissionKey] LIKE N'ORG.LABAUDIT%' OR [PermissionKey] LIKE N'SYSTEM.LABFUNCTIONSCOPE%' OR [PermissionKey] LIKE N'ORG.LABFUNCTIONSCOPE%';

                UPDATE [core].[ControllerMetadatas]
                SET [PermissionKey] = CASE WHEN [PermissionKey] LIKE N'SYSTEM.LABFUNCTIONSCOPE.%'
                        THEN N'ORG.' + SUBSTRING([PermissionKey], 8, 200) ELSE [PermissionKey] END,
                    [ModuleName] = N'SGS.Modules.ORG', [ModuleTitle] = N'組織管理',
                    [ControllerTypeName] = REPLACE([ControllerTypeName],
                        N'SGSFramework.AuthTokenBucket.Controllers.V1.', N'SGS.Modules.ORG.Controllers.V1.')
                WHERE [ControllerTypeName] IN (
                    N'SGSFramework.AuthTokenBucket.Controllers.V1.LabAuditController',
                    N'SGSFramework.AuthTokenBucket.Controllers.V1.LabFunctionScopeController');

                UPDATE [core].[MenuItems]
                SET [Key] = CASE WHEN [Key] LIKE N'SYSTEM.LABFUNCTIONSCOPE.%' THEN N'ORG.' + SUBSTRING([Key], 8, 200) ELSE [Key] END,
                    [PermissionKey] = CASE WHEN [PermissionKey] LIKE N'SYSTEM.LABFUNCTIONSCOPE.%' THEN N'ORG.' + SUBSTRING([PermissionKey], 8, 200) ELSE [PermissionKey] END,
                    [ModuleName] = N'SGS.Modules.ORG'
                WHERE [Key] LIKE N'SYSTEM.LABFUNCTIONSCOPE.%' OR [Key] LIKE N'ORG.LABAUDIT.%';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 還原權限碼與控制器型別；ModuleName 回到 SGSFramework.AuthTokenBucket（組件名稱），標題由啟動同步補回。
            migrationBuilder.Sql("""
                UPDATE [core].[Role_Global_Permissions] SET [permission_key] = N'SYSTEM.' + SUBSTRING([permission_key], 5, 200)
                WHERE [permission_key] = N'ORG.LABFUNCTIONSCOPE';

                UPDATE [core].[AspNetRoleClaims] SET [ClaimValue] = N'SYSTEM.' + SUBSTRING([ClaimValue], 5, 200)
                WHERE [ClaimType] = N'Permission' AND [ClaimValue] LIKE N'ORG.LABFUNCTIONSCOPE.%';

                UPDATE [core].[PermissionMetadata]
                SET [PermissionKey] = CASE WHEN [PermissionKey] LIKE N'ORG.LABFUNCTIONSCOPE.%'
                        THEN N'SYSTEM.' + SUBSTRING([PermissionKey], 5, 200) ELSE [PermissionKey] END,
                    [ModuleName] = N'SGSFramework.AuthTokenBucket'
                WHERE [PermissionKey] LIKE N'ORG.LABAUDIT%' OR [PermissionKey] LIKE N'SYSTEM.LABFUNCTIONSCOPE%' OR [PermissionKey] LIKE N'ORG.LABFUNCTIONSCOPE%';

                UPDATE [core].[ControllerMetadatas]
                SET [PermissionKey] = CASE WHEN [PermissionKey] LIKE N'ORG.LABFUNCTIONSCOPE.%'
                        THEN N'SYSTEM.' + SUBSTRING([PermissionKey], 5, 200) ELSE [PermissionKey] END,
                    [ModuleName] = N'SGSFramework.AuthTokenBucket',
                    [ControllerTypeName] = REPLACE([ControllerTypeName],
                        N'SGS.Modules.ORG.Controllers.V1.', N'SGSFramework.AuthTokenBucket.Controllers.V1.')
                WHERE [ControllerTypeName] IN (
                    N'SGS.Modules.ORG.Controllers.V1.LabAuditController',
                    N'SGS.Modules.ORG.Controllers.V1.LabFunctionScopeController');

                UPDATE [core].[MenuItems]
                SET [Key] = CASE WHEN [Key] LIKE N'ORG.LABFUNCTIONSCOPE.%' THEN N'SYSTEM.' + SUBSTRING([Key], 5, 200) ELSE [Key] END,
                    [PermissionKey] = CASE WHEN [PermissionKey] LIKE N'ORG.LABFUNCTIONSCOPE.%' THEN N'SYSTEM.' + SUBSTRING([PermissionKey], 5, 200) ELSE [PermissionKey] END,
                    [ModuleName] = N'SGSFramework.AuthTokenBucket'
                WHERE [Key] LIKE N'ORG.LABFUNCTIONSCOPE.%' OR [Key] LIKE N'ORG.LABAUDIT.%';
                """);
        }
    }
}
