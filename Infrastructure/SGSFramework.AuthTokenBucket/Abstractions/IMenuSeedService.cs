using System;
using System.Collections.Generic;
using System.Text;

namespace SGSFramework.AuthTokenBucket.Abstractions
{
    /// <summary>
    /// 動態選單自動掃描與種子同步服務介面
    /// </summary>
    public interface IMenuSeedService
    {
        /// <summary>
        /// 執行動態選單種子同步，將 Attribute 宣告之 IsMenu 節點解析並組裝為 Label(領域類別) -> Section(模組) -> Group(區塊) -> Page(頁面) 樹狀結構寫入資料庫；只有一頁或與模組同名的 Group 會省略 (SeedMenu:FlattenSinglePageGroups)
        /// </summary>
        /// <param name="cancellationToken">取消權牌</param>
        /// <returns>非同步任務</returns>
        Task SeedAndSyncMenusAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 依單一功能目前的 IsMenu 狀態立即同步其選單頁面節點：
        /// IsMenu = true 時建立（或恢復顯示）Section → Group → Page 節點；IsMenu = false 時隱藏該頁面節點，
        /// 並隱藏因此變空的自動產生群組。僅處理指定功能，不影響其他選單節點。
        /// </summary>
        /// <param name="controllerMetadataId">功能中繼資料識別碼</param>
        /// <param name="cancellationToken">取消權牌</param>
        /// <returns>非同步任務</returns>
        Task SyncFunctionMenuAsync(Guid controllerMetadataId, CancellationToken cancellationToken = default);

        /// <summary>
        /// 依 Controller 層級的 IsMenu 設定立即同步其選單群組節點（Label → Section → Group）：
        /// isMenu = true 時建立（或恢復顯示並更新名稱 / 圖示 / 排序）群組節點；
        /// isMenu = false 時，若該群組已無可見子節點則隱藏，否則保留以免連帶隱藏既有頁面。
        /// </summary>
        /// <param name="moduleName">來源模組名稱</param>
        /// <param name="controllerName">Controller 名稱</param>
        /// <param name="isMenu">是否作為選單群組</param>
        /// <param name="title">群組顯示名稱</param>
        /// <param name="icon">群組圖示</param>
        /// <param name="order">群組排序</param>
        /// <param name="cancellationToken">取消權牌</param>
        Task SyncControllerMenuAsync(string moduleName, string controllerName, bool isMenu, string? title, string? icon, int order, CancellationToken cancellationToken = default);

        /// <summary>
        /// 重建選單：先將現有 MenuItems 備份成 JSON 檔，再刪除全部節點並依 Attribute 重新種子
        /// (領域類別 → 模組 → 區塊 → 頁面)，最後還原自訂欄位、手動新增的節點與 Vue 路由。節點識別碼會改變。
        /// </summary>
        /// <param name="cancellationToken">取消權牌</param>
        /// <returns>備份檔完整路徑（原本沒有任何選單節點時為 null）</returns>
        Task<string?> RebuildMenusAsync(CancellationToken cancellationToken = default);
    }
}
