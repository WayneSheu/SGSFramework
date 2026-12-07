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
    /// 用於限制控制器或方法僅允許特定實驗室存取，並啟用「實驗室隔離」（權限以目前實驗室解析）。
    /// <para>
    /// 兩種用法：<br/>
    /// ① <c>[RequireLaboratory("ME")]</c>：類別寫死在程式（舊用法，行為不變）。<br/>
    /// ② <c>[RequireLaboratory(RuleKey = "ORG.MELABORATORYREPORT")]</c>：實驗室類別條件改由動態規則（RUL「端點存取」規則，
    /// 以規則鍵比對）決定，可在後台修改並經審批；該鍵沒有任何有效規則時一律拒絕（fail-closed）。
    /// </para>
    /// 此屬性使用 DynamicRuleAuthorizationFilter 實現存取權限檢查。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
    public sealed class RequireLaboratoryAttribute : TypeFilterAttribute
    {
        private readonly string[] _allowedCategories;
        private string _ruleKey = string.Empty;

        public RequireLaboratoryAttribute(params string[] allowedCategories) : base(typeof(DynamicRuleAuthorizationFilter))
        {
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
            Arguments = new object[] { _allowedCategories, LabAuthRuleKind.LaboratoryCategory, ReportActions.View, _ruleKey };
    }
}
