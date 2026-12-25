/* =============================================================================
   選單頁面更名 (core.MenuItems.DisplayName)
   執行身分：對 [core].[MenuItems] 具 UPDATE 權限者   對象資料庫：PhysLIMSDB
   - 選單種子不會改寫既有節點的名稱，因此既有資料庫需執行一次；全新資料庫不需執行
   - 只更新名稱仍為舊預設值、且名稱未經管理者自訂的節點，可重複執行
   - 不變更權限鍵、路由、層級與自訂標記；層級由 API 啟動時的選單同步處理 (SeedMenu:FlattenSinglePageGroups)
   - 執行前請先備份 core.MenuItems；執行後會列出本次更新的節點
   ============================================================================= */
USE [PhysLIMSDB];
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Map TABLE ([Key] nvarchar(100) NOT NULL PRIMARY KEY, [OldName] nvarchar(100) NOT NULL, [NewName] nvarchar(100) NOT NULL);
INSERT INTO @Map ([Key], [OldName], [NewName]) VALUES
    (N'SYSTEM.USERMANAGEMENT.READ', N'查詢使用者列表', N'使用者管理'),
    (N'SYSTEM.ROLEMANAGEMENT.READ', N'查詢角色列表', N'角色清單'),
    (N'SYSTEM.FUNCTIONMANAGEMENT.READ', N'系統功能列表', N'系統功能管理'),
    (N'SYSTEM.MENU.READ', N'系統選單樹', N'選單管理'),
    (N'SYSTEM.MODULEMANAGEMENT.READ', N'查詢模組清單', N'模組管理'),
    (N'LOG.LEDGERVERIFICATION.READ', N'帳本資料表清單', N'總帳驗證管理'),
    (N'LOG.LOGMANAGER.READ', N'查詢系統日誌', N'系統日誌管理'),
    (N'LOG.AUDITLOG.READ', N'查詢資料日誌', N'資料日誌管理'),
    (N'LOG.ALERTRULE.READ', N'查詢告警規則', N'告警規則管理'),
    (N'LOG.LOGROTATION.READ', N'換庫狀態', N'日誌換庫管理'),
    (N'RPT.REPORT.READ', N'報告列表', N'檢驗報告管理'),
    (N'PMS.TICKET.READ', N'問題單清單', N'問題單管理');

BEGIN TRANSACTION;

UPDATE m
SET m.[DisplayName] = map.[NewName]
OUTPUT inserted.[Id], inserted.[Key], deleted.[DisplayName] AS [OldName], inserted.[DisplayName] AS [NewName]
FROM [core].[MenuItems] AS m
INNER JOIN @Map AS map ON map.[Key] = m.[Key] AND map.[OldName] = m.[DisplayName]
WHERE m.[Type] = N'Page'
  AND (m.[IsCustomized] = 0
       OR (NULLIF(LTRIM(RTRIM(m.[CustomizedFields])), N'') IS NOT NULL
           AND N',' + REPLACE(m.[CustomizedFields], N' ', N'') + N',' NOT LIKE N'%,DisplayName,%'));

COMMIT TRANSACTION;
GO
