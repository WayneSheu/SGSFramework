using System.Threading;
using System.Threading.Tasks;

namespace SGSFramework.Core.Abstractions.Governance
{
    /// <summary>
    /// 專案管理（PMS）與合約管理的審批治理動態設定：儲存於 core.SystemSettings（分類鍵 <see cref="WorkflowGovernanceSettingKeys.Key"/>），
    /// 由「系統配置」頁維護；未自訂時採用 appsettings 的 PmsGovernance 區段（預設皆為啟用）。
    /// </summary>
    public interface IWorkflowGovernanceSettings
    {
        /// <summary>
        /// 合約核決是否落實職責分離：啟用時，送審者不得核決自己送審的合約，且同一人不得決定同一送審週期的兩個步驟。
        /// 停用時仍須依序完成 PM 初審 → 法務 → 高階主管核決，但允許同一人處理。
        /// </summary>
        Task<bool> IsContractSeparationRequiredAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// CR 變更單是否須 PM 與 Tech Lead 雙簽：停用時內部簽核只需 PM 或 Tech Lead 任一人簽核；
        /// 客戶 CR 仍須客戶簽核（在內部簽核之後）。
        /// </summary>
        Task<bool> IsCrDualSignoffRequiredAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 動態表單（DFM）版本發佈是否須經他人核准（Maker-Checker）：停用時送審即發佈。
        /// </summary>
        Task<bool> IsDfmApprovalRequiredAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 動態表單（DFM）版本核准是否改走工作流程引擎（SGS.Modules.WFL，流程鍵 dfm.version.approval）：
        /// 啟用且工作流模組已安裝、流程已發佈時，送審即起單，由流程結果決定發佈或駁回；否則維持 DFM 內建 Maker-Checker。
        /// 僅在 <see cref="IsDfmApprovalRequiredAsync"/> 為 true 時有意義。
        /// </summary>
        Task<bool> IsDfmWorkflowEnabledAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 指定業務模組（見 <see cref="WorkflowModuleKeys"/>）的核准是否改走工作流程引擎（SGS.Modules.WFL）。
        /// 預設 false：關閉時該模組維持內建審批；開啟僅影響之後的送審，在途單據依原方式完成。
        /// 預設實作回傳 false，讓既有實作不必改動。
        /// </summary>
        Task<bool> IsWorkflowEnabledAsync(string moduleCode, CancellationToken cancellationToken = default) => Task.FromResult(false);

        /// <summary>appsettings 的預設值：合約職責分離</summary>
        bool DefaultContractSeparationRequired { get; }

        /// <summary>appsettings 的預設值：CR 雙簽</summary>
        bool DefaultCrDualSignoffRequired { get; }

        /// <summary>appsettings 的預設值：動態表單版本須核准（Dfm:RequireApproval）</summary>
        bool DefaultDfmApprovalRequired { get; }

        /// <summary>appsettings 的預設值：動態表單核准走工作流程（Dfm:UseWorkflow，預設 false）</summary>
        bool DefaultDfmWorkflowEnabled { get; }
    }

    /// <summary>core.SystemSettings 中專案 / 合約審批設定的分類鍵</summary>
    public static class WorkflowGovernanceSettingKeys
    {
        public const string Key = "PmsGovernance";
    }

    /// <summary>可改走工作流程的業務模組代碼（<see cref="IWorkflowGovernanceSettings.IsWorkflowEnabledAsync"/> 的參數）</summary>
    public static class WorkflowModuleKeys
    {
        public const string Rul = "RUL";
        public const string PmsContract = "PMS_CONTRACT";
        public const string PmsCr = "PMS_CR";
        public const string Qtn = "QTN";
        public const string Req = "REQ";
    }

    /// <summary>core.SystemSettings 中 PmsGovernance 設定的 JSON 內容（WorkflowModules：模組代碼 → 是否走工作流程，缺漏視為 false）</summary>
    public sealed record WorkflowGovernanceSettingValue(
        bool ContractSeparationRequired = true, bool CrDualSignoffRequired = true, bool? DfmApprovalRequired = null, bool? DfmUseWorkflow = null,
        System.Collections.Generic.IReadOnlyDictionary<string, bool>? WorkflowModules = null);
}
