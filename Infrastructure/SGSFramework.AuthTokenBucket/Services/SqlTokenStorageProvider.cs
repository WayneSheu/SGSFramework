using Bogus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Logings;
using SGSFramework.Core.HttpAuditProviders;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Models;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace SGSFramework.AuthTokenBucket.Services
{
    /// <summary>
    /// SQL-based implementation of the token storage provider. This class is responsible for managing user refresh tokens in a SQL database. It provides methods to add, update, and retrieve tokens based on user ID and device ID. The class uses Entity Framework Core for database operations.
    /// 基於 SQL 的令牌儲存提供者的實作。
    /// 此類別負責在 SQL 資料庫中管理使用者刷新令牌。它提供了基於使用者 ID 和裝置 ID 新增, 更新和檢索令牌的方法。
    /// 此類別使用 Entity Framework Core 進行資料庫操作。
    /// </summary>
    /// <typeparam name="TDbContext"></typeparam>
    public sealed class SqlTokenStorageProvider<TDbContext> : ITokenStorageProvider
        where TDbContext : DbContext, ITokenDbContext
    {
        private readonly IAuditProvider _auditProvider;
        private readonly ILogger<SqlTokenStorageProvider<TDbContext>> _logger;
        private readonly ISecurityLogger _securityLogger;
        private readonly TDbContext _context;

        public SqlTokenStorageProvider(TDbContext context, IAuditProvider auditProvider, ILogger<SqlTokenStorageProvider<TDbContext>> logger, ISecurityLogger securityLogger)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _auditProvider = auditProvider ?? throw new ArgumentNullException(nameof(auditProvider));
            _securityLogger = securityLogger ?? throw new ArgumentNullException(nameof(securityLogger));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>
        /// Retrieves the active session for a given user ID and device ID. This method returns the first non-dead, expired token that matches the criteria.
        /// 取得給定使用者 ID 和裝置 ID 的活動會話。
        /// 此方法傳回第一個符合條件的非失效過期的 UserRefreshToken 物件。
        /// </summary>
        /// <param name="userId"></param>
        /// <param name="deviceId"></param>
        /// <returns></returns>
        public async Task<UserRefreshToken?> GetActiveSessionAsync(string userId, string deviceId)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(deviceId))
                {
                    return null;
                }

                return await _context.UserRefreshTokens
                    .AsNoTracking()
                    .Where(t => t.UserId == userId
                             && t.DeviceId == deviceId
                             && !t.IsDead
                             && t.ExpiresAt > DateTime.UtcNow)
                    .FirstOrDefaultAsync();
            }
            catch (Exception)
            {
                throw;
            }
        }

        /// <summary>
        /// 換票被拒絕後，回頭查該裝置那一列（不論 IsDead）推斷失效原因。唯讀、不鎖列，查詢失敗時回傳 Unknown，
        /// 不影響授權結果（僅用於產生精準的前端文案）。
        /// 注意：變更／重設密碼等流程會先凍結再「整批刪除」死亡的列，這類情況會得到 NotFound。
        /// </summary>
        public async Task<SessionEndReason> GetSessionEndReasonAsync(string userId, string deviceId)
        {
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(deviceId))
            {
                return SessionEndReason.Unknown;
            }

            try
            {
                var row = await _context.UserRefreshTokens
                    .AsNoTracking()
                    .Where(t => t.UserId == userId && t.DeviceId == deviceId)
                    .Select(t => new { t.IsFrozen, t.RiskReason, t.ExpiresAt })
                    .FirstOrDefaultAsync();

                return SessionRiskReasons.Classify(
                    row is not null,
                    row?.IsFrozen ?? false,
                    row?.RiskReason,
                    row is not null && row.ExpiresAt <= DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "查詢工作階段失效原因失敗，改用通用原因。UserId: {UserId}, DeviceId: {DeviceId}", userId, deviceId);
                return SessionEndReason.Unknown;
            }
        }

        /// <summary>
        /// 檢查是否已經存在相同 UserId 和 DeviceId 的 UserRefreshToken 物件。如果存在，則更新其屬性；否則，新增一筆新記錄。
        /// </summary>
        /// <param name="tokenEntity"></param>
        /// <returns></returns>
        public async Task SaveInitialSessionAsync(UserRefreshToken tokenEntity)
        {
            ArgumentNullException.ThrowIfNull(tokenEntity);

            var strategy = _context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    var existingSession = await _context.UserRefreshTokens
                        .FirstOrDefaultAsync(x => x.UserId == tokenEntity.UserId && x.DeviceId == tokenEntity.DeviceId);

                    if (existingSession != null)
                    {
                        existingSession.RefreshTokenHash = tokenEntity.RefreshTokenHash;
                        existingSession.ExpiresAt = tokenEntity.ExpiresAt;
                        existingSession.CreatedAt = DateTime.UtcNow;
                        existingSession.RotatedAt = null;
                        existingSession.IsDead = false;

                        // 重新登入即視為全新工作階段：清除前一次熔斷 / 登出 / 擠出留下的標記，
                        // 否則此列會「活著但仍被標為凍結」，被線上人數 / 有效 Session 查詢排除，
                        // 且日後失效時一律被誤判為 AccountLocked
                        existingSession.IsFrozen = false;
                        existingSession.RiskReason = null;
                        existingSession.LastActiveAt = tokenEntity.LastActiveAt;
                        existingSession.DeviceName = tokenEntity.DeviceName;
                        existingSession.ClientIp = tokenEntity.ClientIp;

                        _context.UserRefreshTokens.Update(existingSession);
                    }
                    else
                    {
                        await _context.UserRefreshTokens.AddAsync(tokenEntity);
                    }

                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();
                }
                catch (Exception)
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }

        /// <summary>
        /// 驗證並輪換令牌。此方法會檢查舊雜湊值是否有效，然後使用新值更新令牌。
        /// </summary>
        /// <param name="userId"></param>
        /// <param name="deviceId"></param>
        /// <param name="oldHash">old RefreshTokenHash</param>
        /// <param name="newHash">new RefreshTokenHash</param>
        /// <param name="expiresAt">到期日</param>
        /// <param name="gracePeriodSeconds"></param>
        /// <returns></returns>
        public async Task<RotationResult?> ValidateAndRotateTokenAsync(
            string userId,
            string deviceId,
            string oldHash,
            string newHash,
            DateTime expiresAt,
            int gracePeriodSeconds)
        {
            var strategy = _context.Database.CreateExecutionStrategy();

            return await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    var currentClientIp = _auditProvider.RemoteIp ?? string.Empty;

                    // 🚀 【架構關鍵修復】強制嵌入 WITH (ROWLOCK, UPDLOCK) 行級更新鎖
                    // 確保分散式多裝置高併發換票時在 MSSQL 2025 內嚴格線性排隊，徹底消除 Race Condition
                    var tokenInDb = await _context.UserRefreshTokens
                        .FromSqlRaw(@"
                            SELECT * FROM [core].[UserRefreshTokens] WITH (ROWLOCK, UPDLOCK)
                            WHERE [UserId] = {0} AND [DeviceId] = {1} AND [IsDead] = 0",
                            userId, deviceId)
                        .FirstOrDefaultAsync();

                    if (tokenInDb == null)
                    {
                        await transaction.RollbackAsync();
                        return null;
                    }

                    // Refresh Token 已超過到期時間（滑動視窗：每次換票成功會延長 RefreshTokenExpirationDays）：
                    // 一律拒絕，不得換票續命。放在雜湊比對之前，避免久未使用的舊票被誤判為重放攻擊。
                    if (tokenInDb.ExpiresAt <= DateTime.UtcNow)
                    {
                        await transaction.RollbackAsync();
                        _logger.LogWarning(
                            "Refresh Token 已到期，拒絕換票。UserId: {UserId}, DeviceId: {DeviceId}, ExpiresAt: {ExpiresAt:o}",
                            userId, deviceId, tokenInDb.ExpiresAt);
                        return null;
                    }

                    var oldJwtId = tokenInDb.Id;

                    // 分支一：正常換票成功
                    if (tokenInDb.RefreshTokenHash == oldHash)
                    {
                        tokenInDb.RefreshTokenHash = newHash;
                        tokenInDb.RotatedAt = DateTime.UtcNow;
                        tokenInDb.LastActiveAt = tokenInDb.RotatedAt.Value;
                        tokenInDb.ExpiresAt = expiresAt;

                        var newJwtId = tokenInDb.Id;

                        _context.UserRefreshTokens.Update(tokenInDb);
                        await _context.SaveChangesAsync();
                        await transaction.CommitAsync();

                        // 資安審計點記錄（已修復格式化變數對應）
                        _securityLogger.LogSecurity(
                            eventCode: "SEC-200-RotationStatus.Success",
                            eventCategory: "ValidateAndRotateToken",
                            userId: userId,
                            clientIp: currentClientIp,
                            messageTemplate: "權杖煥發成功。用戶: {UserId}, 來源IP: {ClientIp}, 舊權杖Id: {oldJwtId}, 新權杖ID: {newJwtId}",
                            userId, currentClientIp, oldJwtId, newJwtId
                        );

                        return new RotationResult
                        {
                            Status = RotationStatus.Success,
                            ExpiresAt = expiresAt
                        };
                    }

                    // 分支二：落入寬限期（Grace Period）內的前端重複發送，允許複用舊票
                    if (tokenInDb.RotatedAt.HasValue &&
                        (DateTime.UtcNow - tokenInDb.RotatedAt.Value).TotalSeconds <= gracePeriodSeconds)
                    {
                        await transaction.RollbackAsync();
                        return new RotationResult
                        {
                            Status = RotationStatus.GracePeriodMatch,
                            ExpiresAt = tokenInDb.ExpiresAt
                        };
                    }

                    // 分支三：超越寬限期的重複換票，判定為惡意重放攻擊！強制擊殺會話
                    tokenInDb.IsDead = true;
                    tokenInDb.RiskReason = SessionRiskReasons.ReplayTerminated;
                    _context.UserRefreshTokens.Update(tokenInDb);
                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();

                    // 資安審計點記錄
                    _securityLogger.LogSecurity(
                        eventCode: "SEC-403-Forbidden",
                        eventCategory: "ValidateAndRotateToken",
                        userId: userId,
                        clientIp: currentClientIp,
                        messageTemplate: "偵測到重播攻擊。用戶: {UserId}, 來源IP: {ClientIp}",
                        userId, currentClientIp
                    );

                    return new RotationResult
                    {
                        Status = RotationStatus.ReplayAttackDetected,
                        ExpiresAt = tokenInDb.ExpiresAt
                    };
                }
                catch (Exception)
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }

        /// <summary>
        /// 對用戶設備數量設定上限。如果使用者會話數超過允許值，系統將刪除最早的會話。
        /// </summary>
        /// <param name="userId"></param>
        /// <param name="maxDeviceCount"></param>
        /// <returns></returns>
        public async Task EnforceMaxDeviceLimitAsync(string userId, int maxDeviceCount)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(userId);
            if (maxDeviceCount <= 0) return;

            var strategy = _context.Database.CreateExecutionStrategy();

            await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    var activeSessions = await _context.UserRefreshTokens
                        .Where(x => x.UserId == userId && !x.IsDead)
                        .OrderBy(x => x.LastActiveAt)
                        .ToListAsync();

                    int currentCount = activeSessions.Count;
                    if (currentCount >= maxDeviceCount)
                    {
                        int overflowCount = currentCount - maxDeviceCount + 1;
                        var sessionsToRevoke = activeSessions.Take(overflowCount);

                        foreach (var session in sessionsToRevoke)
                        {
                            session.IsDead = true;
                            session.RefreshTokenHash = string.Empty;
                            session.ReusedTokenCache = null;
                            session.RiskReason = $"{SessionRiskReasons.EvictedPrefix}：超越最大裝置限制 ({maxDeviceCount})。";
                        }

                        _context.UserRefreshTokens.UpdateRange(sessionsToRevoke);
                        await _context.SaveChangesAsync();
                    }

                    await transaction.CommitAsync();
                }
                catch (Exception)
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }

        /// <summary>
        /// 凍結並撤銷該使用者的所有會話。
        /// Freeze and revoke all sessions for a user due to risk.
        /// </summary>
        /// <param name="userId"></param>
        /// <param name="riskReason"></param>
        /// <returns></returns>
        public async Task<bool> FreezeAndRevokeAllSessionsAsync(string userId, string riskReason)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(userId);

            var strategy = _context.Database.CreateExecutionStrategy();

            return await strategy.ExecuteAsync(async () =>
            {
                int affectedRows = await _context.UserRefreshTokens
                    .Where(x => x.UserId == userId)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(x => x.IsFrozen, true)
                        .SetProperty(x => x.IsDead, true)
                        .SetProperty(x => x.RiskReason, riskReason)
                        .SetProperty(x => x.RefreshTokenHash, string.Empty));

                return affectedRows > 0;
            });
        }

        /// <summary>
        /// 修復並清除使用者的所有凍結會話。
        /// Remediate and clear all frozen sessions for a user. This will delete all sessions that are marked as 'dead' but not yet removed from the database.
        /// 這將刪除所有標記為「已失效」但尚未從資料庫中移除的會話。
        /// </summary>
        /// <param name="userId"></param>
        /// <returns></returns>
        public async Task<bool> RemediateAndClearFrozenSessionsAsync(string userId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(userId);

            var strategy = _context.Database.CreateExecutionStrategy();

            return await strategy.ExecuteAsync(async () =>
            {
                int affectedRows = await _context.UserRefreshTokens
                    .Where(x => x.UserId == userId && x.IsDead)
                    .ExecuteDeleteAsync();

                return affectedRows > 0;
            });
        }

        /// <summary>
        /// 用戶主動登出特定裝置
        /// 根據用戶ID、裝置 ID 刪除特定使用者會話。這將把該會話標記為「已失效」並清除其關聯資料。
        /// </summary>
        /// <param name="userId"></param>
        /// <param name="deviceId"></param>
        /// <returns></returns>
        public async Task<bool> RemoveSessionAsync(string userId, string deviceId)
        {
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(deviceId)) return false;

            var strategy = _context.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    var session = await _context.UserRefreshTokens
                        .FirstOrDefaultAsync(x => x.UserId == userId && x.DeviceId == deviceId && !x.IsDead);

                    if (session == null)
                    {
                        await transaction.RollbackAsync();
                        return false;
                    }

                    session.IsDead = true;
                    session.RefreshTokenHash = string.Empty;
                    session.ReusedTokenCache = null;
                    session.RiskReason = SessionRiskReasons.LoggedOutDevice;

                    _context.UserRefreshTokens.Update(session);
                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();
                    return true;
                }
                catch (Exception)
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }

        /// <summary>
        /// 用戶主動登出所有裝置
        /// 根據用戶ID，把該使用者所有會話標記為「已失效」並清除其關聯資料。
        /// </summary>
        /// <param name="userId"></param>
        /// <returns></returns>
        public async Task<bool> RemoveAllSessionsAsync(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId)) return false;

            var strategy = _context.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    var activeSessions = await _context.UserRefreshTokens
                        .Where(x => x.UserId == userId && !x.IsDead)
                        .ToListAsync();

                    if (!activeSessions.Any())
                    {
                        await transaction.RollbackAsync();
                        return true;
                    }

                    foreach (var session in activeSessions)
                    {
                        session.IsDead = true;
                        session.RefreshTokenHash = string.Empty;
                        session.ReusedTokenCache = null;
                        session.RiskReason = SessionRiskReasons.LoggedOutAll;
                    }

                    _context.UserRefreshTokens.UpdateRange(activeSessions);
                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();
                    return true;
                }
                catch (Exception)
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }

        /// <summary>
        /// 管理者或用戶遠端強制撤銷特定裝置會話
        /// 撤銷使用者在特定裝置上的會話。這將把該會話標記為“已失效”，並清除其關聯資料。
        /// </summary>
        /// <param name="userId"></param>
        /// <param name="deviceId"></param>
        /// <returns></returns>
        public async Task RevokeDeviceSessionAsync(string userId, string deviceId)
        {
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(deviceId)) return;

            var strategy = _context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    var session = await _context.UserRefreshTokens
                        .FirstOrDefaultAsync(x => x.UserId == userId && x.DeviceId == deviceId && !x.IsDead);

                    if (session != null)
                    {
                        session.IsDead = true;
                        session.RefreshTokenHash = string.Empty;
                        session.RiskReason = SessionRiskReasons.RevokedRemote;
                        _context.UserRefreshTokens.Update(session);
                        await _context.SaveChangesAsync();
                    }
                    await transaction.CommitAsync();
                }
                catch (Exception)
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }

        /// <summary>
        /// 用戶執行身份安全防禦：除當前裝置之外強制強制撤銷。
        /// </summary>
        /// <param name="userId"></param>
        /// <param name="currentDeviceId"></param>
        /// <returns></returns>
        public async Task RevokeAllOtherSessionsAsync(string userId, string currentDeviceId)
        {
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(currentDeviceId)) return;

            var strategy = _context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    var otherSessions = await _context.UserRefreshTokens
                        .Where(x => x.UserId == userId && x.DeviceId != currentDeviceId && !x.IsDead)
                        .ToListAsync();

                    if (otherSessions.Any())
                    {
                        foreach (var session in otherSessions)
                        {
                            session.IsDead = true;
                            session.RefreshTokenHash = string.Empty;
                            session.RiskReason = $"{SessionRiskReasons.RevokedOthersPrefix}：除當前裝置 [{currentDeviceId}] 之外強制撤銷。";
                        }
                        _context.UserRefreshTokens.UpdateRange(otherSessions);
                        await _context.SaveChangesAsync();
                    }
                    await transaction.CommitAsync();
                }
                catch (Exception)
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }

        /// <summary>
        /// 關鍵稽核點：
        /// SEC-202-SESSION-REVOCATION：用戶在變更密碼或防禦宣告時，強制撤銷非當前裝置以外的所有其他工作階段連線。
        /// </summary>
        /// <param name="userId"></param>
        /// <param name="currentDeviceId"></param>
        /// <param name="clientIp"></param>
        /// <returns></returns>
        public async Task RevokeOtherSessionsAsync(string userId, string currentDeviceId, string clientIp)
        {
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(currentDeviceId)) return;

            var strategy = _context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    var otherSessions = await _context.UserRefreshTokens
                        .Where(x => x.UserId == userId && x.DeviceId != currentDeviceId && !x.IsDead)
                        .ToListAsync();

                    if (otherSessions.Any())
                    {
                        foreach (var session in otherSessions)
                        {
                            session.IsDead = true;
                            session.RefreshTokenHash = string.Empty;
                            session.RiskReason = $"{SessionRiskReasons.RevokedOthersPrefix}：除當前裝置 [{currentDeviceId}] 之外強制撤銷。";
                        }
                        _context.UserRefreshTokens.UpdateRange(otherSessions);
                        await _context.SaveChangesAsync();

                        using (Serilog.Context.LogContext.PushProperty("LogType", "Security"))
                        using (Serilog.Context.LogContext.PushProperty("UserId", userId))
                        using (Serilog.Context.LogContext.PushProperty("EventCategory", "Auth.SessionPurge"))
                        using (Serilog.Context.LogContext.PushProperty("ClientIp", clientIp))
                        {
                            _logger.LogInformation("[Security-Event:SEC-202-SESSION-REVOCATION] 用戶執行身份防禦，已強制撤銷裝置 [{CurrentDeviceId}] 以外的 {Count} 個作用中工作階段。來源IP: {ClientIp}", currentDeviceId, otherSessions.Count, clientIp);
                        }
                    }
                    await transaction.CommitAsync();
                }
                catch (Exception)
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });
        }
    }
}