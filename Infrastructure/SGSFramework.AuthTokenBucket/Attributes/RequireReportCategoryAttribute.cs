using Microsoft.AspNetCore.Mvc;
using SGSFramework.AuthTokenBucket.Filters;
using SGSFramework.AuthTokenBucket.RuleEngine.Abstractions;
using SGSFramework.Core.Abstractions.Entities.ReportCategories;
using System;
using System.Collections.Generic;
using System.Text;

namespace SGSFramework.AuthTokenBucket.Attributes
{
    /// <summary>
    /// 此屬性用於指定特定操作或控制器是否需要特定的 SGS 報表類別存取權限。
    /// 透過 DynamicRuleAuthorizationFilter 執行 ReportCategoryRule：目前實驗室須承作任一指定類別，
    /// 且使用者具該類別之指定動作授權（報告類別主檔 + 類別授權）。
    /// <para>
    /// 兩種用法：<br/>
    /// ① <c>[RequireReportCategory("ENV", "ISO14064")]</c>：類別寫死在程式（舊用法，行為不變）。<br/>
    /// ② <c>[RequireReportCategory(ReportActions.View, RuleKey = "ORG.MELABORATORYREPORT.CATEGORY")]</c>：
    /// 「需要哪些報告類別」改由動態規則（RUL 端點存取規則，目標為報告類別授權情境）決定，可在後台修改並經審批；
    /// 該鍵沒有任何有效規則時一律拒絕（fail-closed）。所需動作仍由屬性參數指定。
    /// </para>
    /// 單筆報告的授權（狀態、職能分立、簽署資格等）不受此屬性影響，仍由報告授權政策判定。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
    public sealed class RequireReportCategoryAttribute : TypeFilterAttribute
    {
        private readonly string[] _allowedCategories;
        private readonly ReportActions _requiredAction;
        private string _ruleKey = string.Empty;

        /// <summary>
        /// 初始化 <see cref="RequireReportCategoryAttribute"/> 類別的新執行個體（檢核瀏覽授權）。
        /// </summary>
        /// <param name="allowedCategories">允許存取的 SGS 報表類別代碼陣列</param>
        public RequireReportCategoryAttribute(params string[] allowedCategories)
            : this(ReportActions.View, allowedCategories)
        {
        }

        /// <summary>
        /// 初始化 <see cref="RequireReportCategoryAttribute"/> 類別的新執行個體，並指定所需動作。
        /// </summary>
        /// <param name="requiredAction">所需的報告類別動作（單一動作）</param>
        /// <param name="allowedCategories">允許存取的 SGS 報表類別代碼陣列（使用 RuleKey 時可省略）</param>
        public RequireReportCategoryAttribute(ReportActions requiredAction, params string[] allowedCategories)
            : base(typeof(DynamicRuleAuthorizationFilter))
        {
            _requiredAction = requiredAction;
            _allowedCategories = allowedCategories ?? Array.Empty<string>();
            RebuildArguments();
        }

        /// <summary>端點存取規則鍵（對應 RUL「端點存取」規則的欄位）。設定後類別條件改由動態規則決定。</summary>
        public string RuleKey
        {
            get => _ruleKey;
            set
            {
                _ruleKey = value ?? string.Empty;
                RebuildArguments();
            }
        }

        // TypeFilter 以建構子引數建立過濾器；規則鍵以空字串代表未設定（TypeFilter 不接受 null 引數）
        private void RebuildArguments() =>
            Arguments = new object[] { _allowedCategories, LabAuthRuleKind.ReportCategory, _requiredAction, _ruleKey };
    }
}
