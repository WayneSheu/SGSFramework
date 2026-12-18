#nullable enable
using Serilog;
using SGSFramework.Core.Abstractions.Logings;
using System;
using System.Security.Cryptography;
using System.Text;

namespace SGSFramework.SystemLog.Services
{
    /// <summary>
    /// 全域防篡改資安審計日誌管理器，確保所有安全事件都能被追蹤與稽核
    /// </summary>
    public sealed class SecurityLogger : ISecurityLogger
    {
        private readonly Serilog.ILogger _securityLogger;

        public SecurityLogger()
        {
            // 初始化時指定 SourceContext，確保精準路由
            // 確保 SourceContext 統一，方便在 ELK/Splunk 中篩選
            _securityLogger = Log.ForContext("SourceContext", "SecurityEventSource");
        }

        // 優化後的關鍵點：引入 eventCode 作為關鍵索引，統一格式
        public void LogSecurityWarning(string eventCode, string messageTemplate, params object?[] propertyValues)
        {
            // 確保每一個安全警告都帶有 EventCode
            _securityLogger.Warning($"[EventCode:{eventCode}] {messageTemplate}", propertyValues);
        }

        public void LogSecurity(
            string eventCode,
            string eventCategory,
            string? userId,
            string clientIp,
            string messageTemplate,
            params object?[] propertyValues)
        {
            ArgumentNullException.ThrowIfNull(messageTemplate);
            ArgumentException.ThrowIfNullOrEmpty(eventCode);
            ArgumentException.ThrowIfNullOrEmpty(eventCategory);
            ArgumentException.ThrowIfNullOrEmpty(clientIp);

            try
            {
                // 1. 強型別防禦性處理
                string safeUserId = userId ?? "ANONYMOUS";
                string decoratedTemplate = $"[{eventCode}] {messageTemplate}";

                // 2. 擷取或生成當前請求的 CorrelationId (精準對齊資料庫欄位)
                // 與系統日誌、資料日誌共用同一個追蹤碼（請求外的背景作業則產生新的）
                string correlationId = SGSFramework.Core.Tracing.CorrelationContext.CurrentOrNew();

                // 3. 統一事件嚴重性判斷，確保 AlertId 生成與輸出層級完全對齊
                bool isFatal = IsFatalEvent(eventCode);
                bool isWarning = IsWarningEvent(eventCode);
                bool isAlertable = isFatal || isWarning;

                string? alertId = isAlertable ? Guid.NewGuid().ToString("n") : null;

                // 4. 計算確定性安全防禦特徵雜湊 (Fingerprint)
                string fingerprint = ComputeSecurityFingerprint(eventCode, eventCategory, safeUserId, clientIp, messageTemplate);

                // 5. 將所有一等公民屬性壓入日誌 Context 字典中
                var scopedLogger = _securityLogger
                    .ForContext("LogType", "Security")
                    .ForContext("EventCategory", eventCategory)
                    .ForContext("UserId", safeUserId)
                    .ForContext("ClientIp", clientIp)
                    .ForContext("CorrelationId", correlationId)
                    .ForContext("AlertId", alertId)
                    .ForContext("Fingerprint", fingerprint);

                // 6. 依據事件嚴重性分級輸出
                if (isFatal)
                {
                    scopedLogger.Fatal(decoratedTemplate, propertyValues);
                }
                else if (isWarning)
                {
                    scopedLogger.Warning(decoratedTemplate, propertyValues);
                }
                else
                {
                    scopedLogger.Information(decoratedTemplate, propertyValues);
                }
            }
            catch (Exception ex)
            {
                Serilog.Debugging.SelfLog.WriteLine($"[AuditLogger Critical Error] Failed to log security event: {ex.Message}");
            }
        }

        private static bool IsFatalEvent(string eventCode) =>
            eventCode.StartsWith("SEC-911", StringComparison.OrdinalIgnoreCase) ||
            eventCode.Contains("SEC-MOD-001", StringComparison.OrdinalIgnoreCase) ||
            eventCode.Contains("MALFORMED", StringComparison.OrdinalIgnoreCase) ||
            eventCode.Contains("ATTACK", StringComparison.OrdinalIgnoreCase);

        private static bool IsWarningEvent(string eventCode) =>
            eventCode.Contains("401", StringComparison.OrdinalIgnoreCase) ||
            eventCode.Contains("403", StringComparison.OrdinalIgnoreCase) ||
            eventCode.Contains("423", StringComparison.OrdinalIgnoreCase) ||
            eventCode.Contains("LOCKED", StringComparison.OrdinalIgnoreCase) ||
            eventCode.Contains("LOCKOUT", StringComparison.OrdinalIgnoreCase) ||
            eventCode.Contains("INVALID", StringComparison.OrdinalIgnoreCase) ||
            eventCode.Contains("REPLAY", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 運用密碼學雜湊計算確定性(Deterministic)防禦特徵，提供資安表追蹤依據
        /// </summary>
        private static string ComputeSecurityFingerprint(string eventCode, string category, string userId, string ip, string template)
        {
            string rawInput = $"{eventCode}|{category}|{userId}|{ip}|{template}";
            byte[] inputBytes = Encoding.UTF8.GetBytes(rawInput);
            byte[] hashBytes = SHA256.HashData(inputBytes);
            return Convert.ToHexString(hashBytes).ToLowerInvariant();
        }
    }
}
