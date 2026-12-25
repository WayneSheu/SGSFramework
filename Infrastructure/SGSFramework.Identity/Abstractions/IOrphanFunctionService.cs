using SGSFramework.Identity.DTOs;

namespace SGSFramework.Identity.Abstractions
{
    /// <summary>
    /// 孤兒功能 (程式碼已移除、資料庫仍殘留) 的偵測與管理者手動清除服務
    /// </summary>
    public interface IOrphanFunctionService
    {
        /// <summary>
        /// 預覽目前的孤兒功能清單 (唯讀，不異動資料)
        /// </summary>
        Task<IReadOnlyList<OrphanFunctionDto>> GetOrphansAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 清除指定的孤兒功能與其選單頁面節點。伺服器端會重新驗證每個識別碼仍為孤兒，不信任用戶端的預覽結果；
        /// 並寫入稽核紀錄與廣播通知。不刪除權限定義、角色授權與權限位元。
        /// </summary>
        /// <param name="ids">要清除的功能識別碼 (上限 <see cref="MaxPurgeBatchSize"/>)</param>
        /// <param name="clientIp">操作來源 IP</param>
        /// <param name="cancellationToken">取消權杖</param>
        Task<OrphanPurgeResultDto> PurgeAsync(IReadOnlyCollection<Guid> ids, string? clientIp, CancellationToken cancellationToken = default);

        /// <summary>單次清除上限</summary>
        public const int MaxPurgeBatchSize = 500;
    }
}
