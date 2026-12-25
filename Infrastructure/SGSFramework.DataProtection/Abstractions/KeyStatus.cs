using System;
using System.Collections.Generic;
using System.Text;
using SGSFramework.Core.Abstractions.Statuses;

namespace SGSFramework.DataProtection.Abstractions
{
    /// <summary>
    /// 表示 HSM 中金鑰的當前生命週期狀態
    /// </summary>
    [StatusEnum("core.encryptionKey", "加密金鑰狀態")]
    public enum KeyStatus
    {
        [System.ComponentModel.DataAnnotations.Display(Name = "使用中", Description = "可正常使用，處於金鑰有效期限內")]
        [StatusTone(StatusTones.Success)]
        Active,     // 可正常使用，處於金鑰有效期限內
        [System.ComponentModel.DataAnnotations.Display(Name = "已過期", Description = "超過有效期限，嚴禁進行加密，僅允許特定的解密操作")]
        [StatusTone(StatusTones.Neutral)]
        Expired,    // 超過有效期限，嚴禁進行加密，僅允許特定的解密操作
        [System.ComponentModel.DataAnnotations.Display(Name = "已撤銷", Description = "因安全性事件（如洩漏）被強制撤銷，嚴禁任何操作")]
        [StatusTone(StatusTones.Danger)]
        Revoked,    // 因安全性事件（如洩漏）被強制撤銷，嚴禁任何操作
        [System.ComponentModel.DataAnnotations.Display(Name = "疑似遭竄改", Description = "疑似遭竄改，系統應觸發緊急告警")]
        [StatusTone(StatusTones.Danger)]
        Compromised,// 疑似遭竄改，系統應觸發緊急告警
        [System.ComponentModel.DataAnnotations.Display(Name = "暫時凍結", Description = "暫時凍結（如維護中）")]
        [StatusTone(StatusTones.Warning)]
        Suspended   // 暫時凍結（如維護中）
    }
}
