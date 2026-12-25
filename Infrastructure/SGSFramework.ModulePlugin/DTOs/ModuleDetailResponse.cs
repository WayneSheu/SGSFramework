using System;
using System.Collections.Generic;
using System.Text;

namespace SGSFramework.ModulePlugin.DTOs
{
    /// <summary>
    /// 模組完整詳細資訊回應模型
    /// </summary>
    public sealed class ModuleDetailResponse
    {
        public string ModuleName { get; set; } = string.Empty;

        /// <summary>模組顯示標題 (取自資料庫 ModuleMetadata.ModuleTitle)</summary>
        public string ModuleTitle { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string AssemblyPath { get; set; } = string.Empty;
        public bool IsActive { get; set; }

        /// <summary>已上傳但尚未生效，須重新啟動 API 才能使用</summary>
        public bool IsRestartPending { get; set; }
        public DateTime? LastLoadedAt { get; set; }
        public string? Checksum { get; set; }

        /// <summary>領域分類 (取自 [Module] 的 Domain)</summary>
        public string? Domain { get; set; }

        /// <summary>模組說明 (取自 [Module] 的 Description)</summary>
        public string? Description { get; set; }
    }
}
