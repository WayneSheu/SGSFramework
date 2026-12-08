using SGSFramework.Core.Abstractions.Entities.Identities;

namespace SGSFramework.AuthTokenBucket.Controllers.V1.DTOs
{
    /// <summary>
    /// 「我的實驗室」清單項目（GET api/v1/auth/my-labs）：使用者目前可切換進入的一間實驗室。
    /// </summary>
    public sealed record MyLabItemDto
    {
        /// <summary>區域實驗室識別鍵；切換實驗室時以此作為 TargetLabId</summary>
        public Guid TenantLabId { get; init; }

        /// <summary>實驗室代碼，例如 ME01</summary>
        public string LabCode { get; init; } = string.Empty;

        /// <summary>實驗室名稱，例如 ME-五股</summary>
        public string LabName { get; init; } = string.Empty;

        /// <summary>是否為使用者的主要實驗室（清單排序時置於最前）</summary>
        public bool IsPrimary { get; init; }

        /// <summary>
        /// 歸屬類別：0＝主要、1＝兼任、2＝支援。
        /// 僅經由稽核指派取得、或系統管理員清單中的項目為 null，請以 IsPrimary / IsAuditAssignment 判斷。
        /// </summary>
        public LabAssignmentType? AssignmentType { get; init; }

        /// <summary>歸屬生效日；支援類別即支援起日</summary>
        public DateTimeOffset? EffectiveDate { get; init; }

        /// <summary>歸屬失效日；支援類別即支援迄日（當天結束）。null＝無期限</summary>
        public DateTimeOffset? ExpiryDate { get; init; }

        /// <summary>上層（實驗室別）代碼，例如 ME；用於清單分組</summary>
        public string? ParentLabCode { get; init; }

        /// <summary>true＝僅經由稽核指派取得存取（非人事歸屬）；稽核角色權限僅於稽核期間生效</summary>
        public bool IsAuditAssignment { get; init; }

        /// <summary>有效稽核指派的起日；無稽核指派時為 null</summary>
        public DateTimeOffset? AccessFrom { get; init; }

        /// <summary>有效稽核指派的迄日；無稽核指派時為 null</summary>
        public DateTimeOffset? AccessUntil { get; init; }
    }
}
