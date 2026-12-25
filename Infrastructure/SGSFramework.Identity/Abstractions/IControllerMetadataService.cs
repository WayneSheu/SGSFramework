using SGSFramework.Identity.DTOs;
using System;
using System.Collections.Generic;
using System.Text;

namespace SGSFramework.Identity.Abstractions
{
    /// <summary>
    /// 系統控制器中繼資料服務介面
    /// </summary>
    public interface IControllerMetadataService
    {
        /// <summary>
        /// 取得系統所有控制器中繼資料清單
        /// </summary>
        /// <param name="includeInactive">是否包含已停用的功能 (功能管理頁面需顯示停用項目以便重新啟用)</param>
        /// <param name="cancellationToken">非同步取消權牌</param>
        /// <returns>控制器中繼資料清單集合</returns>
        Task<IEnumerable<ControllerMetadataDto>> GetAllControllerMetadatasAsync(bool includeInactive = false, CancellationToken cancellationToken = default);

        /// <summary>
        /// 更新指定功能之啟用狀態（停用時必填原因，並寫入稽核紀錄、廣播通知所有連線使用者）
        /// </summary>
        /// <param name="id">中繼資料識別碼 (Guid)</param>
        /// <param name="change">狀態變更內容（目標狀態、原因、公告、預計恢復時間、來源 IP）</param>
        /// <param name="cancellationToken">非同步取消權牌</param>
        /// <returns>更新後的中繼資料 DTO</returns>
        Task<ControllerMetadataDto> UpdateFunctionStatusAsync(Guid id, FunctionStatusChange change, CancellationToken cancellationToken = default);

        /// <summary>
        /// 批次更新指定 Controller 下所有功能的啟用狀態（規則同 <see cref="UpdateFunctionStatusAsync"/>：
        /// 停用必填原因、每筆功能各寫一筆稽核紀錄、廣播一次通知）。已是目標狀態的功能不變動。
        /// </summary>
        /// <returns>實際變更狀態的功能數量</returns>
        Task<int> UpdateControllerStatusAsync(string moduleName, string controllerName, FunctionStatusChange change, CancellationToken cancellationToken = default);

        /// <summary>
        /// 編輯指定功能的顯示欄位（名稱 / 說明 / 排序 / 圖示），並標記為已自訂，使啟動同步不再覆蓋
        /// </summary>
        Task<ControllerMetadataDto> UpdateFunctionMetadataAsync(Guid id, FunctionMetadataChange change, CancellationToken cancellationToken = default);

        /// <summary>
        /// 取得指定功能的狀態異動歷程（新到舊，最多 200 筆）
        /// </summary>
        Task<IReadOnlyList<FunctionStatusLogDto>> GetFunctionStatusLogsAsync(Guid id, CancellationToken cancellationToken = default);

        /// <summary>
        /// 取得目前所有手動停用功能的公告，供全體使用者查看
        /// </summary>
        Task<IReadOnlyList<FunctionNoticeDto>> GetActiveNoticesAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 編輯模組層級的顯示名稱與排序（僅影響顯示，不改變權限歸屬）
        /// </summary>
        Task UpdateModuleGroupAsync(string moduleName, ModuleGroupChange change, CancellationToken cancellationToken = default);

        /// <summary>
        /// 編輯 Controller 層級的顯示名稱、圖示、排序與顯示用父模組（僅影響顯示，不改變權限歸屬）
        /// </summary>
        Task UpdateControllerGroupAsync(string moduleName, string controllerName, ControllerGroupChange change, CancellationToken cancellationToken = default);

        /// <summary>
        /// 將功能改掛顯示於其他 Controller 之下（僅影響顯示，不改變權限歸屬）
        /// </summary>
        Task UpdateFunctionGroupAsync(Guid id, FunctionGroupChange change, CancellationToken cancellationToken = default);


    }



}
