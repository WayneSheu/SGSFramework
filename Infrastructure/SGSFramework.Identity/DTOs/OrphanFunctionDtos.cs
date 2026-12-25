namespace SGSFramework.Identity.DTOs
{
    /// <summary>
    /// 孤兒功能：資料庫仍有中繼資料列，但程式碼 (已載入的 MVC 動作) 已不存在，且同步時已被軟停用
    /// </summary>
    public sealed class OrphanFunctionDto
    {
        public Guid Id { get; init; }
        public string ModuleName { get; init; } = string.Empty;
        public string ModuleTitle { get; init; } = string.Empty;
        public string ControllerName { get; init; } = string.Empty;
        public string ActionName { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public string PermissionKey { get; init; } = string.Empty;

        /// <summary>是否有以此功能產生的選單頁面節點 (清除時會一併刪除)</summary>
        public bool HasMenuNode { get; init; }
    }

    /// <summary>
    /// 孤兒功能清除結果
    /// </summary>
    public sealed class OrphanPurgeResultDto
    {
        /// <summary>實際刪除的功能中繼資料列數</summary>
        public int DeletedFunctions { get; init; }

        /// <summary>實際刪除的選單節點數 (頁面，以及已卸載模組因此清空的區塊 / 群組 / 領域標題)</summary>
        public int DeletedMenuNodes { get; init; }

        /// <summary>要求清除但不符合孤兒條件、因而略過的識別碼 (已恢復啟用、不存在、選單節點尚有子節點等)</summary>
        public IReadOnlyList<Guid> SkippedIds { get; init; } = [];

        /// <summary>
        /// 已刪除功能所使用、且清除後不再被任何功能參照的權限鍵。
        /// 為維持權限位元穩定，權限定義與角色授權不會自動刪除，請由管理者另行評估。
        /// </summary>
        public IReadOnlyList<string> UnreferencedPermissionKeys { get; init; } = [];
    }
}
