/* =============================================================================
   PhysLIMS 工作流程外掛模組 (SGS.Modules.WFL) 資料庫權限設定
   執行身分：DBA (db_owner 或 sysadmin)   對象資料庫：PhysLIMSDB
   - 流程定義、流程實例、簽核步驟與任務、時間軸、部門主管、職等、代理人、
     簽核矩陣規則與 Outbox 訊息位於 [wf] Schema
     （注意：Schema 名稱為 wf，與模組代碼 WFL 不同；模組 WFLDB_Initial 於 API 啟動時建立）
   - 部署帳號 (deploy_sgs_user) 於 API 啟動時建立資料表；若部署帳號無權授權
     （Schema 由 dbo 擁有），請先執行本腳本再啟動 API
   - 延續 20261027_grant_least_privilege_accounts.sql 的最小權限原則
   - 本腳本可重複執行
   ============================================================================= */
USE [PhysLIMSDB];
GO

IF SCHEMA_ID(N'wf') IS NULL
    EXEC (N'CREATE SCHEMA [wf] AUTHORIZATION [dbo]');
GO

-- 執行期帳號：流程與簽核資料讀寫
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[wf] TO [app_sgs_user];
GO

-- 部署帳號：建立 / 異動資料表
GRANT ALTER, CONTROL ON SCHEMA::[wf] TO [deploy_sgs_user];
GO
