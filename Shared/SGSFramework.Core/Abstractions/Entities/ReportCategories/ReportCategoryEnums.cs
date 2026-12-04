using SGSFramework.Core.Abstractions.Statuses;
#nullable enable

namespace SGSFramework.Core.Abstractions.Entities.ReportCategories
{
    using System;

    /// <summary>
    /// 報告類別授權動作（可組合）
    /// </summary>
    [Flags]
    public enum ReportActions
    {
        None = 0,
        /// <summary>瀏覽</summary>
        View = 1,
        /// <summary>編輯 / 數據登錄</summary>
        Edit = 2,
        /// <summary>審核（核可 / 退回）</summary>
        Review = 4,
        /// <summary>准發 / 簽署</summary>
        Sign = 8,
        /// <summary>作廢 / 重發核准</summary>
        Void = 16,
        /// <summary>下載正式報告</summary>
        Download = 32,
        /// <summary>檢視稽核軌跡</summary>
        ViewAudit = 64,
        /// <summary>檢視盲樣之客戶 / 來源識別資訊</summary>
        ViewBlindIdentity = 128
    }

    /// <summary>
    /// 報告法規密級
    /// </summary>
    public enum ConfidentialityLevel
    {
        /// <summary>常規報告</summary>
        Normal = 0,
        /// <summary>機密報告</summary>
        Confidential = 1,
        /// <summary>特檢 / 高度機密（僅限明確指派人員）</summary>
        Restricted = 2
    }

    /// <summary>
    /// 授權資料範圍
    /// </summary>
    public enum ReportDataScope
    {
        /// <summary>僅限被指派（經手）之報告</summary>
        Assigned = 0,
        /// <summary>所屬區域實驗室（分公司）內全部報告</summary>
        Lab = 1,
        /// <summary>跨分公司全域</summary>
        Global = 2
    }

    /// <summary>
    /// 報告類別適用範圍
    /// </summary>
    public enum ReportCategoryScope
    {
        /// <summary>全域：由系統管理者維護，可指派多個區域實驗室承作</summary>
        Global = 0,

        /// <summary>實驗室專屬：屬於單一區域實驗室，僅該實驗室承作，可由該實驗室管理者維護</summary>
        Lab = 1
    }

    /// <summary>
    /// 授權對象類型
    /// </summary>
    public enum GrantPrincipalType
    {
        User = 0,
        Role = 1,

        /// <summary>區域實驗室：PrincipalId 為 TenantLabId，授予該實驗室全體有效成員，且僅於該實驗室生效</summary>
        Lab = 2
    }

    /// <summary>
    /// 報告生命週期狀態
    /// </summary>
    [StatusEnum("rpt.report", "報告生命週期狀態")]
    public enum ReportLifecycleStatus
    {
        [System.ComponentModel.DataAnnotations.Display(Name = "草稿")]
        [StatusTone(StatusTones.Neutral)]
        Draft = 0,
        [System.ComponentModel.DataAnnotations.Display(Name = "審核中")]
        [StatusTone(StatusTones.Warning)]
        InReview = 1,
        [System.ComponentModel.DataAnnotations.Display(Name = "已審核")]
        [StatusTone(StatusTones.Info)]
        Reviewed = 2,
        [System.ComponentModel.DataAnnotations.Display(Name = "已發行")]
        [StatusTone(StatusTones.Success)]
        Published = 3,
        [System.ComponentModel.DataAnnotations.Display(Name = "已作廢")]
        [StatusTone(StatusTones.Danger)]
        Voided = 4
    }
}
