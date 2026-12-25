using System;
using System.Collections.Generic;
using System.Text;

namespace SGSFramework.Core.Abstractions.Entities.Modules
{
    /// <summary>
    /// 介面：模組實體，提供模組名稱屬性
    /// </summary>
    public interface IControllerMetadata
    {

        Guid Id { get; set; }
        string Version { get; set; }

        string ModuleName { get; set; }//模組名稱屬性，用於標識實體所屬的模組
        string ControllerName { get; set; }
        string ControllerTypeName { get; set; }//控制器類型名稱屬性，用於標識實體所對應的控制器類型名稱
        string? Description { get; set; }
        string ActionName { get; set; }  
        string DisplayName { get; set; } 
        string RouteTemplate { get; set; }
        string PermissionKey { get; set; }
        string? Icon { get; set; }
        int DisplayOrder { get; set; }
        string? ParentMenuName { get; set; }
        bool IsActive { get; set; }

        /// <summary>
        /// 是否由管理者手動停用；啟動同步或模組重新啟用時不得覆蓋為啟用
        /// </summary>
        bool IsManuallyDisabled { get; set; }

        // === 新增：位元遮罩解耦與 Attributes 中繼資料 ===
        /// <summary>
        /// 該 Action 在模組內對應的位元位置 (0 ~ 63)，用於 Bitmask 快速運算
        /// </summary>
        public int? BitPosition { get; set; }

        /// <summary>
        /// 儲存該 Controller 或 Action 上掃描到的完整 Attributes 集合 (JSON 格式)
        /// </summary>
        public string? AttributesJson { get; set; }



    }
}
