/* =============================================================================
   選單 Blazor 路由資料 (core.MenuItems.BlazorRoute)
   執行身分：對 [core].[MenuItems] 具 UPDATE 權限者   對象資料庫：PhysLIMSDB
   前置條件：已套用 Migration AddMenuItemBlazorRoute
   - 只填入空白的 BlazorRoute，不修改 Route（Vue 使用），可重複執行
   - 步驟 1：Route 為 Vue 路由的節點，依對照表填入 Blazor 路由（伺服器資料庫）
   - 步驟 2：Route 本身就是 Blazor 路由的節點，複製到 BlazorRoute（本機資料庫即屬此類）；
     之後 Route 可改為 Vue 路由，不影響 Blazor
   - 不變更自訂標記；管理者曾於選單管理清除 Blazor 路由（CustomizedFields 含 BlazorRoute）者不填入
   - 執行前請先備份 core.MenuItems；執行後會列出本次更新的節點
   ============================================================================= */
USE [PhysLIMSDB];
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;

IF COL_LENGTH(N'core.MenuItems', N'BlazorRoute') IS NULL
BEGIN
    RAISERROR (N'找不到 core.MenuItems.BlazorRoute，請先套用 Migration AddMenuItemBlazorRoute。', 16, 1);
    SET NOEXEC ON; -- 後續批次不執行
END
GO

DECLARE @Map TABLE ([Route] nvarchar(200) NOT NULL PRIMARY KEY, [BlazorRoute] nvarchar(200) NOT NULL);
INSERT INTO @Map ([Route], [BlazorRoute]) VALUES
    (N'/user-management',            N'/sgsframework.system/usermanagement'),  -- 使用者管理
    (N'/system/log/system-log',      N'/sgsframework.system/logmanager'),      -- 系統日誌
    (N'/system/log/data-change-log', N'/sgsframework.system/auditlog'),        -- 資料異動日誌
    (N'/system/log',                 N'/sgsframework.system/logrotation'),     -- 日誌換庫管理
    (N'/permission-group-mo',        N'/sgsframework.system/rolemanagement'),  -- 角色權限
    (N'/user-permission',            N'/sgsframework.system/permission'),      -- 使用者權限（系統權限清單）
    (N'/lab-support',                N'/sgsframework.org/labsupport'),         -- 實驗室支援
    (N'/audit-permission',           N'/sgsframework.org/labaudit'),           -- 稽核權限指派
    (N'/system-settings',            N'/sgsframework.system/systemconfigurations'); -- 環境參數（配置管理）

BEGIN TRANSACTION;

UPDATE m
SET m.[BlazorRoute] = map.[BlazorRoute]
OUTPUT inserted.[Id], inserted.[DisplayName], inserted.[Route], inserted.[BlazorRoute]
FROM [core].[MenuItems] AS m
INNER JOIN @Map AS map ON map.[Route] = m.[Route]
WHERE m.[Type] = N'Page'
  AND (m.[BlazorRoute] IS NULL OR LTRIM(RTRIM(m.[BlazorRoute])) = N'')
  AND N',' + ISNULL(m.[CustomizedFields], N'') + N',' NOT LIKE N'%,BlazorRoute,%';

UPDATE m
SET m.[BlazorRoute] = m.[Route]
OUTPUT inserted.[Id], inserted.[DisplayName], inserted.[Route], inserted.[BlazorRoute]
FROM [core].[MenuItems] AS m
WHERE m.[Type] = N'Page'
  AND (m.[BlazorRoute] IS NULL OR LTRIM(RTRIM(m.[BlazorRoute])) = N'')
  AND N',' + ISNULL(m.[CustomizedFields], N'') + N',' NOT LIKE N'%,BlazorRoute,%'
  AND (m.[Route] LIKE N'/sgs.modules.%'
       OR m.[Route] LIKE N'/sgsframework.%'
       OR m.[Route] = N'/system/menu-management'); -- 兩套前端共用的路徑

COMMIT TRANSACTION;
GO

SET NOEXEC OFF;
GO
