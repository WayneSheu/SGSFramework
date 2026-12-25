using System;
using System.Collections.Generic;
using System.Text;

namespace SGSFramework.Core.Abstractions.Menus
{
    /// <summary>
    /// 定義選單節點自訂保護策略介面，供同步服務判斷既有節點是否保留使用者調整。
    /// </summary>
    public interface IMenuCustomizationPolicy
    {
        /// <summary>
        /// 指示節點是否曾由管理者/使用者手動自訂。
        /// </summary>
        bool IsCustomized { get; }

        /// <summary>
        /// 判斷指定欄位是否已被使用者自訂，若為 true 則自動同步不得覆寫。
        /// </summary>
        /// <param name="fieldName">欄位識別名稱（如 DisplayName、DisplayOrder、Route、Icon、ParentId、IsVisible、IsActive）。</param>
        /// <returns>若欄位已自訂鎖定則回傳 true。</returns>
        bool IsFieldCustomized(string fieldName);
    }
}
