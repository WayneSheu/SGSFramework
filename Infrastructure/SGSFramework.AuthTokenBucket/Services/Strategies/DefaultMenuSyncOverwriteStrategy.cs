using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.Core.Abstractions.Entities.Controller;
using System;
using System.Collections.Generic;
using System.Text;

namespace SGSFramework.AuthTokenBucket.Services.Strategies
{
    /// <summary>
    /// 預設選單同步覆寫策略：凡使用者手動自訂的節點或欄位，在一般啟動/同步流程中一律保留。
    /// </summary>
    public sealed class DefaultMenuSyncOverwriteStrategy : IMenuSyncOverwriteStrategy
    {
        /// <inheritdoc />
        public bool CanOverwriteField(MenuItem menuItem, string fieldName, bool allowOverrideWhenCustomized = false)
        {
            ArgumentNullException.ThrowIfNull(menuItem);

            if (allowOverrideWhenCustomized)
            {
                return true;
            }

            if (menuItem.IsCustomized && !menuItem.IsFieldCustomized(fieldName))
            {
                // 若僅標記 IsCustomized 但 CustomizedFields 為空，視為整筆節點受保護
                if (string.IsNullOrWhiteSpace(menuItem.CustomizedFields))
                {
                    return false;
                }
            }

            return !menuItem.IsFieldCustomized(fieldName);
        }
    }
}
