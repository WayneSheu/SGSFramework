using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text;
using SGSFramework.Core.Abstractions.Statuses;

namespace SGSFramework.Core.Abstractions.Entities.Identities
{
    /// <summary>
    /// 角色帳號狀態定義
    /// </summary>
    [StatusEnum("core.role", "角色狀態")]
    public enum RoleStatus
    {
        /// <summary>
        /// 已停用（暫停指派與權限生效）
        /// </summary>
        [Display(Name = "已停用")]
        [StatusTone(StatusTones.Neutral)]
        Disabled = 0,

        /// <summary>
        /// 啟用中（正常運作）
        /// </summary>
        [Display(Name = "啟用中")]
        [StatusTone(StatusTones.Success)]
        Active = 1,

        /// <summary>
        /// 已鎖定（安全異常凍結）
        /// </summary>
        [Display(Name = "已鎖定")]
        [StatusTone(StatusTones.Danger)]
        Locked = 2,

        /// <summary>
        /// 待審核（新建角色預設狀態：須經他人核准後才啟用；審核前不授予權限、不可加入成員）
        /// </summary>
        [Display(Name = "待審核")]
        [StatusTone(StatusTones.Warning)]
        PendingApproval = 3
    }
}
