using SGSFramework.Core.Abstractions.Entities.Controller;
using System;
using System.Collections.Generic;
using System.Text;

namespace SGSFramework.AuthTokenBucket.Abstractions
{
    /// <summary>
    /// 定義選單同步時針對既有 <see cref="MenuItem"/> 欄位覆寫的策略介面。
    /// </summary>
    public interface IMenuSyncOverwriteStrategy
    {
        /// <summary>
        /// 決定是否允許以自動化同步值覆寫既有 <see cref="MenuItem"/> 欄位。
        /// </summary>
        /// <param name="menuItem">資料庫中既有的選單節點。</param>
        /// <param name="fieldName">目標欄位名稱。</param>
        /// <param name="allowOverrideWhenCustomized">在自訂狀態下是否仍允許覆寫（例如強制同步特定欄位）。</param>
        /// <returns>若允許同步覆寫則回傳 true。</returns>
        bool CanOverwriteField(MenuItem menuItem, string fieldName, bool allowOverrideWhenCustomized = false);
    }
}
