/* =============================================================================
   PhysLIMS 健康檢查外掛模組 (SGS.Modules.HLT) 資料庫權限設定
   執行身分：DBA (db_owner 或 sysadmin)   對象資料庫：PhysLIMSDB
   - 探針結果 (ProbeResult)、探針狀態 (ProbeState) 與 Outbox 訊息位於 [hlt] Schema
     （模組 HLTDB_Initial 於 API 啟動時建立）
   - 部署帳號 (deploy_sgs_user) 於 API 啟動時建立資料表；若部署帳號無權授權
     （Schema 由 dbo 擁有），請先執行本腳本再啟動 API
   - 延續 20261027_grant_least_privilege_accounts.sql 的最小權限原則
   - 本腳本可重複執行
   ============================================================================= */
USE [PhysLIMSDB];
GO

IF SCHEMA_ID(N'hlt') IS NULL
    EXEC (N'CREATE SCHEMA [hlt] AUTHORIZATION [dbo]');
GO

-- 執行期帳號：探針結果、狀態與 Outbox 讀寫
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[hlt] TO [app_sgs_user];
GO

-- 部署帳號：建立 / 異動資料表
GRANT ALTER, CONTROL ON SCHEMA::[hlt] TO [deploy_sgs_user];
GO
