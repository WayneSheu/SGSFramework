using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SGSFramework.Core.Abstractions.Entities.SystemSettings;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SGSFramework.Identity.Services
{
    /// <summary>
    /// 唯讀系統參數的內建欄位說明（種子來源）。鍵為「類別代碼:欄位路徑」；
    /// 加密策略的動態名稱以 * 表示（strategies.*.keyAlias）。新增參數說明時只需在此補一列，重啟即寫入資料庫。
    /// </summary>
    public static class SystemSettingFieldDescriptionDefaults
    {
        public static IReadOnlyDictionary<string, string> All { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["database:autoMigrate"] = "啟動時自動執行資料庫初始化腳本與 EF Core 遷移。僅限開發或內網環境，正式環境建議改用手動遷移。",

            ["seed-menu:enabled"] = "啟動時是否自動同步選單種子。關閉後仍可於選單管理手動同步或重建；全新資料庫的選單會是空的。",
            ["seed-menu:flattenSinglePageGroups"] = "群組只有一頁或與模組同名時，是否省略群組層級。改為否之後，已省略的群組需重建選單才會恢復。",

            ["database-settings:connectionString"] = "主資料庫連線字串（機密，已遮蔽），由環境變數或 claudesettings.json 注入。",
            ["database-settings:enableSensitiveDataLogging"] = "是否在日誌中記錄 SQL 參數實際值；利於除錯，但正式環境應關閉以免洩漏敏感資料。",
            ["database-settings:commandTimeout"] = "單一資料庫指令逾時秒數。",
            ["database-settings:maxRetryCount"] = "遇到暫時性資料庫錯誤時的最大重試次數（1~100）。",
            ["database-settings:maxRetryDelaySeconds"] = "兩次重試之間的最長等待秒數。",
            ["database-settings:useHierarchyId"] = "是否啟用 SQL Server hierarchyid 型別支援（組織樹狀結構使用）。",

            ["cors:allowedOrigins"] = "允許跨域呼叫 API 的前端來源清單（至少一筆）；未列入的來源會被瀏覽器擋下。",

            ["seed-admin:username"] = "首次初始化時建立的管理員帳號。",
            ["seed-admin:email"] = "初始管理員的電子郵件。",
            ["seed-admin:password"] = "初始管理員密碼（機密，已遮蔽），由環境變數 SeedAdmin__Password 注入；未設定時略過建立帳號。",
            ["seed-admin:roleName"] = "初始管理員被指派的角色名稱。",
            ["seed-admin:enableAutoSeed"] = "啟動時是否自動初始化角色與管理員帳號。",

            ["user-provisioning:strategyType"] = "使用者建立與角色指派所採用的策略（Atomic：同交易完成；EventDriven：事件驅動）。",

            ["iis-hosting:appPoolName"] = "IIS 應用程式集區名稱；站台使用不同集區時須修改。",

            ["modular-plugins:pluginsPath"] = "外掛模組 DLL 與設定檔目錄；相對路徑以應用程式目錄為根。",
            ["modular-plugins:trustedThumbprint"] = "受信任的模組簽章憑證指紋；未設定時系統拒絕啟動。",
            ["modular-plugins:restartAfterUpload"] = "上傳或重新啟用模組後是否自動重啟 API（外掛註冊與遷移只在啟動時執行）。本機偵錯建議關閉。",
            ["modular-plugins:restartDelaySeconds"] = "自動重啟前的等待秒數，讓上傳回應先送達（1~60）。",

            ["code-security:provider"] = "程式碼簽章驗證提供者（Windows 使用 DPAPI）。",
            ["code-security:modulePublisher"] = "模組簽章憑證的發行者名稱（階段一：開發團隊）。",
            ["code-security:systemPublisher"] = "系統簽章憑證的發行者名稱（階段二：系統封裝）。",
            ["code-security:signingMode"] = "簽章金鑰保護方式（預設 tpm，使用 TPM 簽名）。",

            ["encryption:defaultStrategy"] = "預設的檔案加密策略名稱，須存在於下列策略清單。",
            ["encryption:strategies.*.keyAlias"] = "該策略使用的金鑰別名（金鑰環內的識別名稱）。",
            ["encryption:strategies.*.keyRotationDays"] = "金鑰輪替週期（天）。",
            ["encryption:strategies.*.useHms"] = "是否由 HMS 金鑰管理服務封裝金鑰；不使用 HMS 時設為否。",

            ["hms:sharedSecret"] = "與 HMS 服務共用的密鑰（機密，已遮蔽），由環境變數 HmsSettings__SharedSecret 注入。",
            ["hms:baseUrl"] = "HMS 金鑰管理服務位址。"
        };

        /// <summary>拆解「類別代碼:欄位路徑」；欄位路徑可含冒號以外的任何字元</summary>
        internal static (string CategoryCode, string FieldPath) Split(string key)
        {
            var idx = key.IndexOf(':', StringComparison.Ordinal);
            return (key[..idx], key[(idx + 1)..]);
        }
    }

    /// <summary>
    /// 啟動時把內建欄位說明寫入 core.SystemSettingFieldDescriptions（Migration 完成後才啟動）。
    /// 新增列；文字與內建不同且 <c>IsCustomized = false</c> 的列會更新；已自訂（IsCustomized = true）的列不覆蓋。
    /// 寫入失敗不阻擋系統啟動，畫面僅少了說明文字。
    /// </summary>
    public sealed class SystemSettingFieldDescriptionSeeder(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger<SystemSettingFieldDescriptionSeeder> logger) : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
                var set = dbContext.Set<SystemSettingFieldDescription>();

                var existing = (await set.ToListAsync(cancellationToken))
                    .ToDictionary(x => (x.CategoryCode, x.FieldPath));

                var now = timeProvider.GetUtcNow();
                int added = 0, updated = 0;

                foreach (var (key, text) in SystemSettingFieldDescriptionDefaults.All)
                {
                    var (category, path) = SystemSettingFieldDescriptionDefaults.Split(key);

                    if (!existing.TryGetValue((category, path), out var row))
                    {
                        set.Add(new SystemSettingFieldDescription
                        {
                            CategoryCode = category,
                            FieldPath = path,
                            Description = text,
                            UpdatedAt = now
                        });
                        added++;
                    }
                    else if (!row.IsCustomized && !string.Equals(row.Description, text, StringComparison.Ordinal))
                    {
                        row.Description = text;
                        row.UpdatedAt = now;
                        updated++;
                    }
                }

                if (added + updated > 0)
                {
                    await dbContext.SaveChangesAsync(cancellationToken);
                }

                logger.LogInformation("系統配置欄位說明種子完成：新增 {Added} 筆、更新 {Updated} 筆。", added, updated);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 不阻擋系統啟動：說明僅供閱讀（資料表未建立等供應商例外也一併記錄後略過，與 HealthSettingsStartupLoader 一致）
                logger.LogError(ex, "寫入系統配置欄位說明失敗，畫面將暫無說明文字。");
            }
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
