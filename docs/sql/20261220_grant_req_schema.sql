/* =============================================================================
   PhysLIMS AI 輔助需求分析外掛模組 (SGS.Modules.REQ) 資料庫權限設定
   執行身分：DBA (db_owner 或 sysadmin)   對象資料庫：PhysLIMSDB
   - 需求文件、條目、澄清題、凍結基準、會簽、稽核軌跡、AI 作業與 Outbox 位於 [req] Schema
     （模組 REQDB_Initial 於 API 啟動時建立，含 Append-only／不可變 trigger）
   - 部署帳號 (deploy_sgs_user) 於 API 啟動時建立資料表；ReqMigrationService 亦會嘗試授權執行期帳號，
     若部署帳號無權授權（Schema 由 dbo 擁有），請先執行本腳本再啟動 API
   - 延續 20261027_grant_least_privilege_accounts.sql 的最小權限原則；
     稽核軌跡與凍結基準另以 DENY 收回執行期帳號的 DELETE（trigger 之外的第二道防線）
   ============================================================================= */
USE [PhysLIMSDB];
GO

IF SCHEMA_ID(N'req') IS NULL
    EXEC (N'CREATE SCHEMA [req] AUTHORIZATION [dbo]');
GO

-- 執行期帳號：需求資料
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[req] TO [app_sgs_user];
GO

-- 部署帳號：建立 / 異動資料表與 trigger
GRANT ALTER, CONTROL ON SCHEMA::[req] TO [deploy_sgs_user];
GO

-- 防竄改：資料表建立後執行（首次部署請於 API 啟動完成遷移後再執行本段）
IF OBJECT_ID(N'[req].[RequirementAuditHistories]', N'U') IS NOT NULL
BEGIN
    DENY UPDATE, DELETE ON OBJECT::[req].[RequirementAuditHistories] TO [app_sgs_user];
END
GO

IF OBJECT_ID(N'[req].[RequirementBaselines]', N'U') IS NOT NULL
BEGIN
    -- 僅允許更新向量同步與 PDF 附件欄位（快照欄位另由 trigger 擋）
    DENY DELETE ON OBJECT::[req].[RequirementBaselines] TO [app_sgs_user];
END
GO
