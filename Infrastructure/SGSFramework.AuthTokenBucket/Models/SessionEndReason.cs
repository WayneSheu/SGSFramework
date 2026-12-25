using Microsoft.IdentityModel.Tokens;

namespace SGSFramework.AuthTokenBucket.Models
{
    /// <summary>
    /// 工作階段（Refresh Token）無法再換票的原因，用於回應前端並顯示對應的登入逾時文案。
    /// 依 <c>core.UserRefreshTokens</c> 該裝置那一列的狀態與 <c>RiskReason</c> 稽核事由推斷。
    /// </summary>
    public enum SessionEndReason
    {
        /// <summary>無法判斷（維持通用的「工作階段失效」）</summary>
        Unknown = 0,

        /// <summary>找不到該裝置的工作階段紀錄（從未建立、已被清理或資料庫已重置）</summary>
        NotFound,

        /// <summary>使用者自己在此裝置或全部裝置登出</summary>
        LoggedOut,

        /// <summary>超過最大裝置數上限，被較新的登入擠出</summary>
        EvictedByDeviceLimit,

        /// <summary>被使用者或管理員從遠端撤銷（含「登出其他裝置」）</summary>
        RevokedRemotely,

        /// <summary>帳號被安全鎖定（密碼變更、狀態變更、管理員凍結、緊急熔斷等）</summary>
        AccountLocked,

        /// <summary>先前偵測到 Refresh Token 重放，該工作階段已被終止</summary>
        ReplayDetected,

        /// <summary>Refresh Token 已超過到期時間（閒置過久，未在期限內換票）</summary>
        Expired
    }

    /// <summary>
    /// 換票被拒絕的例外。訊息固定為 <c>ACCOUNT_FROZEN_OR_INVALID_SESSION</c>，
    /// 讓既有以訊息比對的 catch 篩選條件維持有效，並額外攜帶可辨識的 <see cref="Reason"/>。
    /// </summary>
    public sealed class SessionRefreshRejectedException : SecurityTokenException
    {
        public const string RejectedMessage = "ACCOUNT_FROZEN_OR_INVALID_SESSION";

        public SessionEndReason Reason { get; }

        public SessionRefreshRejectedException(SessionEndReason reason)
            : base(RejectedMessage)
        {
            Reason = reason;
        }
    }

    /// <summary>
    /// <c>RiskReason</c> 稽核事由的統一文字：寫入端與判斷端共用，避免兩邊字串不一致而誤判。
    /// </summary>
    public static class SessionRiskReasons
    {
        public const string LoggedOutDevice = "用戶主動登出特定裝置。";
        public const string LoggedOutAll = "用戶主動登出全裝置 (Global Logout)。";
        public const string RevokedRemote = "管理者或用戶遠端強制撤銷特定裝置會話。";
        public const string ReplayTerminated = "偵測到 Refresh Token 重放攻擊，工作階段已終止。";

        // 以前綴比對的事由（後段含動態內容）
        public const string EvictedPrefix = "系統自動執行 LIFO 被動擠出策略";
        public const string RevokedOthersPrefix = "用戶執行身份安全防禦";
        public const string LoggedOutPrefix = "用戶主動登出";
        public const string RevokedRemotePrefix = "管理者或用戶遠端強制撤銷";
        public const string ReplayPrefix = "偵測到 Refresh Token 重放";

        /// <summary>依工作階段狀態與稽核事由推斷原因（列不存在時 rowExists 傳 false）</summary>
        /// <param name="isExpired">該列的到期時間是否已過；僅在沒有其他明確事由時才判為 <see cref="SessionEndReason.Expired"/></param>
        public static SessionEndReason Classify(bool rowExists, bool isFrozen, string? riskReason, bool isExpired = false)
        {
            if (!rowExists)
            {
                return SessionEndReason.NotFound;
            }

            if (isFrozen)
            {
                return SessionEndReason.AccountLocked;
            }

            if (string.IsNullOrWhiteSpace(riskReason))
            {
                return isExpired ? SessionEndReason.Expired : SessionEndReason.Unknown;
            }

            if (riskReason.StartsWith(LoggedOutPrefix, StringComparison.Ordinal))
            {
                return SessionEndReason.LoggedOut;
            }

            if (riskReason.StartsWith(EvictedPrefix, StringComparison.Ordinal))
            {
                return SessionEndReason.EvictedByDeviceLimit;
            }

            if (riskReason.StartsWith(RevokedRemotePrefix, StringComparison.Ordinal) ||
                riskReason.StartsWith(RevokedOthersPrefix, StringComparison.Ordinal))
            {
                return SessionEndReason.RevokedRemotely;
            }

            if (riskReason.StartsWith(ReplayPrefix, StringComparison.Ordinal))
            {
                return SessionEndReason.ReplayDetected;
            }

            return isExpired ? SessionEndReason.Expired : SessionEndReason.Unknown;
        }
    }
}
