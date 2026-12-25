/* =============================================================================
   ME 實驗室報表範例：報告類別範例資料（開發／展示用，可重複執行）
   執行身分：DBA 或具 core schema 寫入權限者   對象資料庫：PhysLIMSDB

   目的：讓「動態規則」的 ME 實驗室報表範例頁（/sgs.modules.org/melaboratoryreport）能展示「通過」結果。
   規則 ORG.MELABORATORYREPORT.CATEGORY 需要：
     ① 報告類別（ENV、ISO14064、CARBON）存在且啟用
     ② 目前區域實驗室承作該類別
     ③ 使用者（或其角色、或實驗室成員）對該類別有「檢視」授權
   本腳本建立：三個類別、指定區域實驗室承作、並對「該實驗室的有效成員」授與檢視（資料範圍：所屬實驗室）。

   注意：
   - 這是直接寫資料表，繞過「報告類別管理」頁的審批流程；正式環境請改用該頁面設定，不要執行本腳本。
   - 已存在的資料不會被覆蓋（以類別代碼、類別＋實驗室、授權對象＋類別判斷）。
   - 授權快照有快取（最長數分鐘）；執行後重新整理頁面，或重啟 API 即可立即生效。
   - 先調整下方 @LabName 為實際要展示的區域實驗室名稱（org.Organization.Name，需已設定 TenantLabId）。
   ============================================================================= */
USE [PhysLIMSDB];
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @LabName  nvarchar(100) = N'ME-五股';     -- ★ 要展示的區域實驗室名稱
DECLARE @Now      datetimeoffset = SYSDATETIMEOFFSET();
DECLARE @Actor    nvarchar(256)  = N'sample-script';

DECLARE @TenantLabId uniqueidentifier =
(
    SELECT TOP (1) [TenantLabId]
    FROM [org].[Organization]
    WHERE [Name] = @LabName AND [TenantLabId] IS NOT NULL AND [IsDeleted] = 0
);

IF @TenantLabId IS NULL
BEGIN
    RAISERROR(N'找不到區域實驗室「%s」（或尚未設定 TenantLabId），請確認 @LabName。', 16, 1, @LabName);
    RETURN;
END

BEGIN TRANSACTION;

-- 1. 報告類別（大寫代碼；全域、啟用、常規密級）
DECLARE @Categories TABLE ([Code] nvarchar(32), [Name] nvarchar(100), [DisplayOrder] int);
INSERT INTO @Categories VALUES
    (N'ENV',      N'環境檢測',            10),
    (N'ISO14064', N'ISO 14064 溫室氣體',  20),
    (N'CARBON',   N'碳足跡',              30);

INSERT INTO [core].[ReportCategories]
    ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [Scope], [EncryptAtRest], [WatermarkOnDownload],
     [TamperVerification], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy])
SELECT NEWID(), c.[Code], c.[Name], N'ME 實驗室報表範例資料', N'Normal', N'Global', 1, 0, 1, c.[DisplayOrder], 1, @Now, @Actor
FROM @Categories c
WHERE NOT EXISTS (SELECT 1 FROM [core].[ReportCategories] x WHERE x.[Code] = c.[Code]);

-- 若類別已存在但被停用，授權快照會忽略它：列出提醒（不自動啟用，避免改動既有設定）
SELECT [Code], [IsActive] AS [已存在但停用（請至報告類別管理啟用）]
FROM [core].[ReportCategories]
WHERE [Code] IN (N'ENV', N'ISO14064', N'CARBON') AND [IsActive] = 0;

-- 2. 指定區域實驗室承作
INSERT INTO [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName])
SELECT NEWID(), c.[Code], @TenantLabId, @Now, @Actor
FROM @Categories c
WHERE NOT EXISTS
(
    SELECT 1 FROM [core].[ReportCategoryLabAssignments] a
    WHERE a.[CategoryCode] = c.[Code] AND a.[TenantLabId] = @TenantLabId
);

-- 3. 檢視授權：對象為「實驗室」（該實驗室的有效成員），動作 View(1)，資料範圍 Lab，最高密級 Normal
INSERT INTO [core].[ReportCategoryGrants]
    ([Id], [PrincipalType], [PrincipalId], [CategoryCode], [TenantLabId], [Actions], [DataScope], [MaxConfidentiality],
     [EffectiveFrom], [EffectiveTo], [Reason], [CreatedAtUtc], [CreatedBy])
SELECT NEWID(), N'Lab', @TenantLabId, c.[Code], @TenantLabId, 1, N'Lab', N'Normal',
       DATEADD(DAY, -1, @Now), NULL, N'ME 實驗室報表範例（檢視）', @Now, @Actor
FROM @Categories c
WHERE NOT EXISTS
(
    SELECT 1 FROM [core].[ReportCategoryGrants] g
    WHERE g.[PrincipalType] = N'Lab' AND g.[PrincipalId] = @TenantLabId AND g.[CategoryCode] = c.[Code]
      AND g.[RevokedAt] IS NULL AND (g.[EffectiveTo] IS NULL OR g.[EffectiveTo] >= @Now)
);

COMMIT TRANSACTION;

-- 檢查結果
SELECT c.[Code], c.[Name], c.[IsActive],
       CASE WHEN a.[Id] IS NULL THEN N'否' ELSE N'是' END AS [已承作],
       CASE WHEN g.[Id] IS NULL THEN N'否' ELSE N'是' END AS [已授與檢視（實驗室成員）]
FROM [core].[ReportCategories] c
LEFT JOIN [core].[ReportCategoryLabAssignments] a ON a.[CategoryCode] = c.[Code] AND a.[TenantLabId] = @TenantLabId
LEFT JOIN [core].[ReportCategoryGrants] g ON g.[CategoryCode] = c.[Code] AND g.[PrincipalType] = N'Lab'
     AND g.[PrincipalId] = @TenantLabId AND g.[RevokedAt] IS NULL
WHERE c.[Code] IN (N'ENV', N'ISO14064', N'CARBON')
ORDER BY c.[DisplayOrder];
GO
