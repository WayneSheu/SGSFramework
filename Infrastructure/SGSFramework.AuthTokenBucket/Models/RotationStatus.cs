using System;
using System.Collections.Generic;
using System.Text;
using SGSFramework.Core.Abstractions.Statuses;

namespace SGSFramework.AuthTokenBucket.Models
{
    /// <summary>
    /// 雙票輪轉的結果狀態枚舉，表示當前輪轉操作的 outcome
    /// </summary>
    [StatusEnum("core.tokenRotation", "權杖輪替結果")]
    public enum RotationStatus
    {


        /// <summary>
        /// 成功輪轉，生成並核發全新 Token
            /// </summary>
         [System.ComponentModel.DataAnnotations.Display(Name = "成功", Description = "成功輪轉，生成並核發全新 Token")]
         [StatusTone(StatusTones.Success)]
         Success,

        /// <summary>
        /// 處於寬限期內，允許複用上一次快取的 Token，用以應對網絡併發
        /// </summary>
        [System.ComponentModel.DataAnnotations.Display(Name = "寬限期內符合", Description = "處於寬限期內，允許複用上一次快取的 Token，用以應對網絡併發")]
        [StatusTone(StatusTones.Warning)]
        GracePeriodMatch,

        /// <summary>
        /// 🚨 偵測到惡意重放攻擊（Token 被盜用並重複嘗試換票）
        /// </summary>
        [System.ComponentModel.DataAnnotations.Display(Name = "偵測到重放攻擊", Description = "🚨 偵測到惡意重放攻擊（Token 被盜用並重複嘗試換票）")]
        [StatusTone(StatusTones.Danger)]
        ReplayAttackDetected
    }
}
