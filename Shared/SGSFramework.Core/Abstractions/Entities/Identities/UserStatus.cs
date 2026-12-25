using System.ComponentModel.DataAnnotations;
using SGSFramework.Core.Abstractions.Statuses;

namespace SGSFramework.Core.Abstractions.Entities.Identities;

/// <summary>
/// 使用者帳號狀態
/// </summary>
[StatusEnum("core.user", "使用者狀態")]
public enum UserStatus
{
    /// <summary>
    /// 待啟用 / 待審核
    /// </summary>
    [Display(Name = "待啟用")]
    [StatusTone(StatusTones.Warning)]
    Pending = 0,

    /// <summary>
    /// 正常啟用中
    /// </summary>
    [Display(Name = "啟用中")]
    [StatusTone(StatusTones.Success)]
    Active = 1,

    /// <summary>
    /// 已停用 / 暫停使用（如離職、留停）
    /// </summary>
    [Display(Name = "已停用")]
    [StatusTone(StatusTones.Neutral)]
    Disabled = 2,

    /// <summary>
    /// 安全性鎖定（如嘗試登入失敗過多）
    /// </summary>
    [Display(Name = "已鎖定")]
    [StatusTone(StatusTones.Danger)]
    Locked = 3
}