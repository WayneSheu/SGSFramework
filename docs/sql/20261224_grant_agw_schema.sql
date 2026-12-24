/* =============================================================================
   PhysLIMS AI 閘道外掛模組 (SGS.Modules.AGW) 資料庫權限設定
   執行身分：DBA (db_owner 或 sysadmin)   對象資料庫：PhysLIMSDB
   - 用量紀錄與預算位於 [agw] Schema（模組於 API 啟動時建立）
   - API 啟動時會嘗試自動授權；只有日誌出現「無法授予執行期帳號 agw schema 權限」時才需要執行本腳本
   ============================================================================= */
USE [PhysLIMSDB];
GO

IF SCHEMA_ID(N'agw') IS NULL
    EXEC (N'CREATE SCHEMA [agw] AUTHORIZATION [dbo]');
GO

-- 執行期帳號：寫入用量、維護預算、清除過期用量
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[agw] TO [app_sgs_user];
GO

-- 部署帳號：建立 / 異動資料表
GRANT ALTER, CONTROL ON SCHEMA::[agw] TO [deploy_sgs_user];
GO
