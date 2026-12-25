using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PhysLIMS.API.Dbcontexts;

#nullable disable

namespace PhysLIMS.API.Migrations
{
    /// <summary>
    /// AI 算力排程（AiComputeController）改歸外掛模組 SGS.Modules.AIC，權限碼 SYSTEM.AICOMPUTE → AIC.COMPUTE。
    /// 僅更新資料、不改結構；規則同 MoveLabAuditScopeControllersToOrg：保留 Id 與手動停用設定，位元遮罩以控制器為單位故沿用，
    /// API 路由不變。功能列先設為未啟用，由 AIC 模組註冊時恢復；未安裝 AIC 的站台可由「孤兒功能」清除。
    /// </summary>
    [DbContext(typeof(PhysLIMSDbContext))]
    [Migration("20261223100000_MoveAiComputeControllerToAic")]
    public partial class MoveAiComputeControllerToAic : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 冪等前置：AIC 外掛若先於本遷移啟動並自動登錄，保留舊列、刪除重複的新列
            migrationBuilder.Sql("""
                DELETE n
                FROM [core].[ControllerMetadatas] n
                WHERE n.[ModuleName] = N'SGS.Modules.AIC' AND n.[ControllerName] = N'AiComputeController'
                  AND EXISTS (SELECT 1 FROM [core].[ControllerMetadatas] o
                              WHERE o.[ModuleName] = N'SGSFramework.System'
                                AND o.[ControllerName] = n.[ControllerName] AND o.[ActionName] = n.[ActionName]);

                UPDATE r
                SET [permission_key] = N'AIC.COMPUTE'
                FROM [core].[Role_Global_Permissions] r
                WHERE r.[permission_key] = N'SYSTEM.AICOMPUTE'
                  AND NOT EXISTS (SELECT 1 FROM [core].[Role_Global_Permissions] n
                                  WHERE n.[role_id] = r.[role_id] AND n.[permission_key] = N'AIC.COMPUTE');

                UPDATE [core].[AspNetRoleClaims]
                SET [ClaimValue] = N'AIC.COMPUTE.MANAGE'
                WHERE [ClaimType] = N'Permission' AND [ClaimValue] = N'SYSTEM.AICOMPUTE.MANAGE';

                UPDATE [core].[PermissionMetadata]
                SET [PermissionKey] = N'AIC.COMPUTE.MANAGE', [ModuleName] = N'SGS.Modules.AIC', [ModuleTitle] = N'AI 算力排程'
                WHERE [PermissionKey] = N'SYSTEM.AICOMPUTE.MANAGE';

                UPDATE [core].[ControllerMetadatas]
                SET [PermissionKey] = N'AIC.COMPUTE.MANAGE', [ModuleName] = N'SGS.Modules.AIC', [ModuleTitle] = N'AI 算力排程',
                    [ControllerTypeName] = REPLACE([ControllerTypeName],
                        N'SGSFramework.ApiInfrastructure.Controllers.V1.', N'SGS.Modules.AIC.Controllers.V1.'),
                    [IsActive] = 0
                WHERE [ModuleName] = N'SGSFramework.System' AND [ControllerName] = N'AiComputeController';

                -- 使用者直接授權、實驗室功能範圍、職責分離規則與自訂選單沿用新權限碼
                UPDATE [core].[AspNetUserClaims] SET [ClaimValue] = REPLACE([ClaimValue], N'SYSTEM.AICOMPUTE', N'AIC.COMPUTE')
                WHERE [ClaimValue] IN (N'SYSTEM.AICOMPUTE', N'SYSTEM.AICOMPUTE.MANAGE');

                UPDATE [core].[UserGlobalPermissions] SET [PermissionKey] = REPLACE([PermissionKey], N'SYSTEM.AICOMPUTE', N'AIC.COMPUTE')
                WHERE [PermissionKey] IN (N'SYSTEM.AICOMPUTE', N'SYSTEM.AICOMPUTE.MANAGE');

                UPDATE [core].[LabFunctionScopes] SET [PermissionKey] = REPLACE([PermissionKey], N'SYSTEM.AICOMPUTE', N'AIC.COMPUTE')
                WHERE [PermissionKey] IN (N'SYSTEM.AICOMPUTE', N'SYSTEM.AICOMPUTE.MANAGE');

                UPDATE [core].[SodRules] SET [PermissionKeyA] = REPLACE([PermissionKeyA], N'SYSTEM.AICOMPUTE', N'AIC.COMPUTE')
                WHERE [PermissionKeyA] IN (N'SYSTEM.AICOMPUTE', N'SYSTEM.AICOMPUTE.MANAGE');

                UPDATE [core].[SodRules] SET [PermissionKeyB] = REPLACE([PermissionKeyB], N'SYSTEM.AICOMPUTE', N'AIC.COMPUTE')
                WHERE [PermissionKeyB] IN (N'SYSTEM.AICOMPUTE', N'SYSTEM.AICOMPUTE.MANAGE');

                UPDATE [core].[MenuItems]
                SET [Key] = REPLACE([Key], N'SYSTEM.AICOMPUTE.MANAGE', N'AIC.COMPUTE.MANAGE'), [PermissionKey] = REPLACE([PermissionKey], N'SYSTEM.AICOMPUTE.MANAGE', N'AIC.COMPUTE.MANAGE'), [ModuleName] = N'SGS.Modules.AIC'
                WHERE [Key] = N'SYSTEM.AICOMPUTE.MANAGE' OR [PermissionKey] = N'SYSTEM.AICOMPUTE.MANAGE';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE [core].[Role_Global_Permissions] SET [permission_key] = N'SYSTEM.AICOMPUTE'
                WHERE [permission_key] = N'AIC.COMPUTE';

                UPDATE [core].[AspNetRoleClaims] SET [ClaimValue] = N'SYSTEM.AICOMPUTE.MANAGE'
                WHERE [ClaimType] = N'Permission' AND [ClaimValue] = N'AIC.COMPUTE.MANAGE';

                UPDATE [core].[PermissionMetadata]
                SET [PermissionKey] = N'SYSTEM.AICOMPUTE.MANAGE', [ModuleName] = N'SGSFramework.System', [ModuleTitle] = N'系統管理'
                WHERE [PermissionKey] = N'AIC.COMPUTE.MANAGE';

                UPDATE [core].[ControllerMetadatas]
                SET [PermissionKey] = N'SYSTEM.AICOMPUTE.MANAGE', [ModuleName] = N'SGSFramework.System', [ModuleTitle] = N'系統管理',
                    [ControllerTypeName] = REPLACE([ControllerTypeName],
                        N'SGS.Modules.AIC.Controllers.V1.', N'SGSFramework.ApiInfrastructure.Controllers.V1.')
                WHERE [ModuleName] = N'SGS.Modules.AIC' AND [ControllerName] = N'AiComputeController';

                -- 使用者直接授權、實驗室功能範圍、職責分離規則與自訂選單沿用新權限碼
                UPDATE [core].[AspNetUserClaims] SET [ClaimValue] = REPLACE([ClaimValue], N'AIC.COMPUTE', N'SYSTEM.AICOMPUTE')
                WHERE [ClaimValue] IN (N'AIC.COMPUTE', N'AIC.COMPUTE.MANAGE');

                UPDATE [core].[UserGlobalPermissions] SET [PermissionKey] = REPLACE([PermissionKey], N'AIC.COMPUTE', N'SYSTEM.AICOMPUTE')
                WHERE [PermissionKey] IN (N'AIC.COMPUTE', N'AIC.COMPUTE.MANAGE');

                UPDATE [core].[LabFunctionScopes] SET [PermissionKey] = REPLACE([PermissionKey], N'AIC.COMPUTE', N'SYSTEM.AICOMPUTE')
                WHERE [PermissionKey] IN (N'AIC.COMPUTE', N'AIC.COMPUTE.MANAGE');

                UPDATE [core].[SodRules] SET [PermissionKeyA] = REPLACE([PermissionKeyA], N'AIC.COMPUTE', N'SYSTEM.AICOMPUTE')
                WHERE [PermissionKeyA] IN (N'AIC.COMPUTE', N'AIC.COMPUTE.MANAGE');

                UPDATE [core].[SodRules] SET [PermissionKeyB] = REPLACE([PermissionKeyB], N'AIC.COMPUTE', N'SYSTEM.AICOMPUTE')
                WHERE [PermissionKeyB] IN (N'AIC.COMPUTE', N'AIC.COMPUTE.MANAGE');

                UPDATE [core].[MenuItems]
                SET [Key] = REPLACE([Key], N'AIC.COMPUTE.MANAGE', N'SYSTEM.AICOMPUTE.MANAGE'), [PermissionKey] = REPLACE([PermissionKey], N'AIC.COMPUTE.MANAGE', N'SYSTEM.AICOMPUTE.MANAGE'), [ModuleName] = N'SGSFramework.System'
                WHERE [Key] = N'AIC.COMPUTE.MANAGE' OR [PermissionKey] = N'AIC.COMPUTE.MANAGE';
                """);
        }
    }
}
