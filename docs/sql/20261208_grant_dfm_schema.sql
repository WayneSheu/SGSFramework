/* =============================================================================
   PhysLIMS 動態表單外掛模組 (SGS.Modules.DFM) 資料庫權限設定
   執行身分：DBA (db_owner 或 sysadmin)   對象資料庫：PhysLIMSDB
   - 表單定義、版本、填寫紀錄、歷程、索引、單號序號、範本與選單清單位於 [dfm] Schema
     （模組 DFMDB_Initial 於 API 啟動時建立）
   - 部署帳號 (deploy_sgs_user) 於 API 啟動時建立資料表；若部署帳號無權授權
     （Schema 由 dbo 擁有），請先執行本腳本再啟動 API
   - 延續 20261027_grant_least_privilege_accounts.sql 的最小權限原則
   ============================================================================= */
USE [PhysLIMSDB];
GO

IF SCHEMA_ID(N'dfm') IS NULL
    EXEC (N'CREATE SCHEMA [dfm] AUTHORIZATION [dbo]');
GO

-- 執行期帳號：表單定義與填寫資料
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[dfm] TO [app_sgs_user];
GO

-- 部署帳號：建立 / 異動資料表
GRANT ALTER, CONTROL ON SCHEMA::[dfm] TO [deploy_sgs_user];
GO
