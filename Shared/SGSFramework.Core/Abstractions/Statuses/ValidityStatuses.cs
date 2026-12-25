using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace SGSFramework.Core.Abstractions.Statuses;

/// <summary>
/// 稽核指派狀態：由後端依現在時間、撤銷狀態與稽核角色持有情形計算，不落地儲存。
/// 指派本身（<c>LabAuditAssignmentDto.Status</c>）只會是 Upcoming / Active / Expired / Revoked；
/// Suspended 是「有效中但稽核員目前未持有稽核角色」的衍生狀態，僅出現在篩選條件與前端的實際狀態。
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("org.labAudit", "稽核指派狀態", Description = "依時間、撤銷與稽核角色持有情形由後端計算；Suspended 為衍生狀態，只用於篩選與顯示。")]
public enum LabAuditStatus
{
    /// <summary>尚未開始：已建立，但稽核起日尚未到</summary>
    [Display(Name = "尚未開始", Description = "已建立，但稽核起日尚未到，目前還不能進入受稽核實驗室。")]
    [StatusTone(StatusTones.Info)]
    Upcoming = 1,

    /// <summary>稽核中：期間內且未撤銷</summary>
    [Display(Name = "稽核中", Description = "期間內且未撤銷，稽核員可切換進入受稽核實驗室。")]
    [StatusTone(StatusTones.Success)]
    Active = 2,

    /// <summary>已到期：稽核迄日已過</summary>
    [Display(Name = "已到期", Description = "稽核迄日已過，已自動失效。")]
    [StatusTone(StatusTones.Neutral)]
    Expired = 3,

    /// <summary>已撤銷：由管理者撤銷，立即失效</summary>
    [Display(Name = "已撤銷", Description = "已由管理者撤銷，立即失效；可在原期間未結束前還原。")]
    [StatusTone(StatusTones.Danger)]
    Revoked = 4,

    /// <summary>暫停生效：有效中，但稽核員目前未持有稽核角色（衍生狀態）</summary>
    [Display(Name = "暫停生效", Description = "指派有效但稽核員目前沒有稽核角色，角色恢復後自動恢復。")]
    [StatusTone(StatusTones.Warning)]
    Suspended = 5
}

/// <summary>
/// 有效期間類資料（報告類別授權、簽署資格…）的狀態：由後端依起訖時間與撤銷狀態計算，不落地儲存。
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("core.validity", "有效期間狀態", Description = "報告類別授權、簽署資格等有效期間類資料共用；由後端依起訖時間與撤銷狀態計算。")]
public enum ValidityStatus
{
    /// <summary>未生效：起始時間尚未到</summary>
    [Display(Name = "未生效", Description = "起始時間尚未到。")]
    [StatusTone(StatusTones.Info)]
    Upcoming = 1,

    /// <summary>有效：期間內且未撤銷</summary>
    [Display(Name = "有效", Description = "期間內且未撤銷。")]
    [StatusTone(StatusTones.Success)]
    Active = 2,

    /// <summary>已過期：結束時間已過</summary>
    [Display(Name = "已過期", Description = "結束時間已過。")]
    [StatusTone(StatusTones.Neutral)]
    Expired = 3,

    /// <summary>已撤銷</summary>
    [Display(Name = "已撤銷", Description = "已由管理者撤銷，立即失效。")]
    [StatusTone(StatusTones.Danger)]
    Revoked = 4
}
