using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Application.Services;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.WFL.Application.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 WFL Application 層：自建輕量引擎、簽核決議、Outbox 投遞、查詢與設定服務；
    /// 並以 <see cref="WorkflowLauncher"/> 覆蓋 Core 的 <see cref="NullWorkflowLauncher"/>，讓其他模組可起單。
    /// </summary>
    public static IServiceCollection AddModuleWflApplication(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        try
        {
            services.TryAddSingleton(TimeProvider.System);
            services.AddMemoryCache();
            services.AddOptions<WflOptions>().Bind(configuration.GetSection(WflOptions.Section));

            services.AddScoped<IOrgHierarchyReader, SqlOrgHierarchyReader>();
            services.AddScoped<IUserDirectory, IdentityUserDirectory>();
            services.AddScoped<ApproverResolver>();
            services.AddScoped<WorkflowRuntime>();
            services.AddScoped<WflNotifier>();
            services.AddScoped<IWorkflowEngine, LightweightWorkflowEngine>();
            services.AddScoped<IWorkflowLauncher, WorkflowLauncher>();
            services.AddScoped<WorkdayCalendar>();
            services.AddScoped<ApprovalTaskFactory>();
            services.AddScoped<ApprovalDecisionService>();
            services.AddScoped<ApprovalAdjustmentService>();
            services.AddScoped<WorkflowSlaService>();
            services.AddScoped<WorkflowDefinitionService>();
            services.AddScoped<WorkflowQueryService>();
            services.AddScoped<WorkflowReportService>();
            services.AddScoped<OrgSettingsService>();
            services.AddScoped<WorkflowOutboxDispatcher>();
            services.AddScoped<WorkflowAiReviewService>();
            services.AddScoped<WorkflowWaitService>();
            services.AddScoped<WorkflowReassignService>();
            services.AddScoped<WorkflowSubProcessService>();
            services.AddScoped<WflSeeder>();
            services.AddHostedService<WorkflowOutboxWorker>();
            return services;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("[WFL.Application] 依賴服務註冊失敗", ex);
        }
    }
}

/// <summary>系統內建流程定義種子（僅在定義鍵不存在時建立，之後由管理者在流程定義頁維護）</summary>
public sealed class WflSeeder(WorkflowDefinitionService definitions)
{
    public const string DfmVersionApprovalKey = "dfm.version.approval";

    public const string RulChangeApprovalKey = "rul.change.approval";
    public const string PmsContractApprovalKey = "pms.contract.approval";
    public const string PmsCrApprovalKey = "pms.cr.approval";
    public const string QtnQuoteApprovalKey = "qtn.quote.approval";
    public const string PmsCoopEscalationKey = "pms.coop.escalation";
    public const string ReqBaselineApprovalKey = "req.baseline.approval";

    public async Task SeedAsync(CancellationToken ct = default)
    {
        await definitions.SeedPublishedAsync(
            DfmVersionApprovalKey,
            "動態表單版本發佈核准",
            "DFM",
            "動態表單版本送審後由申請人直屬主管核准；找不到主管時改由系統管理員核准。申請人不得核准自己送審的版本。",
            DfmVersionApproval(),
            ct).ConfigureAwait(false);

        await definitions.SeedPublishedAsync(
            RulChangeApprovalKey,
            "動態規則變更核准",
            "RUL",
            "規則新增、修改、停用、啟用與回滾申請，由申請人直屬主管核准；找不到主管時改由系統管理員核准。核准後規則立即生效。",
            SingleManagerApproval("主管核准", "核准生效"),
            ct).ConfigureAwait(false);

        await definitions.SeedPublishedAsync(
            PmsContractApprovalKey,
            "合約核決",
            "PMS_CONTRACT",
            "合約送審後依序由合約 PM 初審、法務審核（有偏離／折衷／自動標示時才進入）、高階主管核決；簽核人由合約成員帶入。"
            + "PM 與法務駁回＝退回談判重新送審；高階主管駁回＝否決，合約取消。關卡節點代碼（pm / legal / exec）請勿更動。",
            PmsContractApproval(),
            ct).ConfigureAwait(false);

        await definitions.SeedPublishedAsync(
            PmsCrApprovalKey,
            "變更單（CR）內部簽核",
            "PMS_CR",
            "CR 決策完成後的內部簽核：雙簽時依序由專案 PM、Tech Lead 簽核；停用雙簽時任一人即可。客戶簽核不在此流程，仍由 PM 代錄。"
            + "任一關駁回＝退回待決策，PM 可調整後重新決策。節點代碼（pm / tl / any）請勿更動。",
            PmsCrApproval(),
            ct).ConfigureAwait(false);

        await definitions.SeedPublishedAsync(
            QtnQuoteApprovalKey,
            "報價審批",
            "QTN",
            "報價送審後的審批：Tech Lead → 業務經理 → 依毛利燈號加 PMO 總監／財務長／總經理，IP 買斷再加法務長。各關簽核人由 QTN 以流程變數帶入（審批人指派與商機 Tech Lead）。"
            + "任一關退件＝整張退件，須衍生新版本。節點代碼（tl / sm / pmo / cfo / ceo / legal）與條件變數請勿更動。",
            QtnQuoteApproval(),
            ct).ConfigureAwait(false);

        await definitions.SeedPublishedAsync(
            PmsCoopEscalationKey,
            "協力逾期升級處理",
            "PMS_AUTO",
            "由 PMS 協力逾期掃描自動起單：規則 pms.coop.overdue 判定為 Block（逾通知期限未通知）時先自動登錄專案風險，再交 PM 確認處理（通知甲方／展延）；"
            + "ManualReview 直接交 PM 確認。申請人為合約 PM，PM 可自行確認。節點代碼（rule / risk / pm）請勿更動。",
            PmsCoopEscalation(),
            ct).ConfigureAwait(false);

        await definitions.SeedPublishedAsync(
            ReqBaselineApprovalKey,
            "需求基準三方會簽",
            "REQ",
            "需求文件送審後依序由 PM、架構師、研發代表會簽，三關皆核准即以 SHA-256 凍結為不可變基準；任一關駁回＝退回草稿修改後重新送審。"
            + "簽核人由送審人指定並以流程變數帶入，送審人不得簽核，同一人不得兼簽兩關。節點代碼（pm / arch / eng）請勿更動。",
            ReqBaselineApproval(),
            ct).ConfigureAwait(false);
    }

    /// <summary>需求基準會簽：PM → 架構師 → 研發代表（ExcludePriorApprovers 確保同一人不兼簽）</summary>
    public static WorkflowModel ReqBaselineApproval() => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Name = "送審", Next = "pm" },
            QtnStep("pm", "PM 會簽", "pmApprovers", "arch"),
            QtnStep("arch", "架構師會簽", "architectApprovers", "eng"),
            QtnStep("eng", "研發代表會簽", "engineeringApprovers", "approved"),
            new WorkflowNode { Id = "approved", Type = NodeType.End, Name = "基準凍結", Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "rejected", Type = NodeType.End, Name = "駁回（退回草稿）", Outcome = ProcessStatus.Rejected }
        ]
    };

    /// <summary>協力逾期升級：規則判定 → Block 先登錄風險 → PM 確認；Pass 直接結案</summary>
    public static WorkflowModel PmsCoopEscalation() => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Name = "協力逾期偵測", Next = "rule" },
            new WorkflowNode { Id = "rule", Type = NodeType.Rule, Name = "協力逾期判定", RuleKey = "pms.coop.overdue", Next = "route" },
            new WorkflowNode
            {
                Id = "route", Type = NodeType.Condition, Name = "依判定分流",
                Branches =
                [
                    new ConditionBranch { When = System.Text.Json.Nodes.JsonNode.Parse("""{"==":[{"var":"ruleDecision"},"Block"]}"""), Next = "risk", Label = "逾通知期限" },
                    new ConditionBranch { When = System.Text.Json.Nodes.JsonNode.Parse("""{"==":[{"var":"ruleDecision"},"Pass"]}"""), Next = "approved", Label = "已無逾期" }
                ],
                Else = "pm"
            },
            new WorkflowNode
            {
                Id = "risk", Type = NodeType.Action, Name = "登錄專案風險", ActionType = ActionKind.Invoke, ActionKey = "pms.risk.register",
                ActionArgument = """{"title":"甲方協力事項逾期且逾書面通知期限","level":"High","mitigation":"儘速發出書面通知並評估工期展延（CR）"}""",
                Next = "pm"
            },
            new WorkflowNode
            {
                Id = "pm", Type = NodeType.Approval, Name = "PM 確認處理", SignMode = SignMode.Or,
                Approvers = [new ApproverSpec { Type = ApproverKind.Variable, Value = "pmApprovers" }],
                OnApproved = "approved", OnRejected = "rejected", AllowReturn = false, AllowSelfApproval = true,
                DueHours = 16, ReminderHours = 8
            },
            new WorkflowNode { Id = "approved", Type = NodeType.End, Name = "已處理", Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "rejected", Type = NodeType.End, Name = "略過", Outcome = ProcessStatus.Rejected }
        ]
    };

    /// <summary>CR 內部簽核：雙簽時 PM → Tech Lead（同一人不得兼簽）；停用雙簽時 PM 或 Tech Lead 任一人</summary>
    public static WorkflowModel PmsCrApproval() => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Name = "決策完成，送簽", Next = "check" },
            new WorkflowNode
            {
                Id = "check", Type = NodeType.Condition, Name = "是否須雙簽",
                Branches = [new ConditionBranch { When = System.Text.Json.Nodes.JsonNode.Parse("""{"==":[{"var":"dualSignoff"},true]}"""), Next = "pm", Label = "雙簽" }],
                Else = "any"
            },
            CrStep("pm", "PM 簽核", "pmApprovers", next: "tl"),
            CrStep("tl", "Tech Lead 簽核", "techLeadApprovers", next: "approved"),
            CrStep("any", "PM 或 Tech Lead 簽核", "anyApprovers", next: "approved"),
            new WorkflowNode { Id = "approved", Type = NodeType.End, Name = "內部簽核完成", Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "rejected", Type = NodeType.End, Name = "駁回（退回待決策）", Outcome = ProcessStatus.Rejected }
        ]
    };

    /// <summary>
    /// 報價審批：Tech Lead → 業務經理 →（黃／紅燈）PMO 總監 →（紅燈）財務長 → 總經理 →（IP 買斷）法務長。
    /// 是否經過 PMO／財務長與總經理／法務長由流程變數 needsPmo／needsCfo／needsLegal 決定（QTN 依毛利燈號路徑帶入）。
    /// </summary>
    public static WorkflowModel QtnQuoteApproval() => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Name = "送審", Next = "tl" },
            QtnStep("tl", "Tech Lead 審批", "tlApprovers", "sm"),
            QtnStep("sm", "業務經理審批", "smApprovers", "c_pmo"),
            QtnCondition("c_pmo", "是否需 PMO 總監", "needsPmo", "pmo", "c_cfo"),
            QtnStep("pmo", "PMO 總監審批", "pmoApprovers", "c_cfo"),
            QtnCondition("c_cfo", "是否需財務長與總經理", "needsCfo", "cfo", "c_legal"),
            QtnStep("cfo", "財務長審批", "cfoApprovers", "ceo"),
            QtnStep("ceo", "總經理審批", "ceoApprovers", "c_legal"),
            QtnCondition("c_legal", "是否需法務長（IP 買斷）", "needsLegal", "legal", "approved"),
            QtnStep("legal", "法務長審批", "legalApprovers", "approved"),
            new WorkflowNode { Id = "approved", Type = NodeType.End, Name = "核准", Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "rejected", Type = NodeType.End, Name = "退件（須衍生新版本）", Outcome = ProcessStatus.Rejected }
        ]
    };

    private static WorkflowNode QtnCondition(string id, string name, string flag, string yes, string no) => new()
    {
        Id = id,
        Type = NodeType.Condition,
        Name = name,
        Branches = [new ConditionBranch { When = System.Text.Json.Nodes.JsonNode.Parse("{\"==\":[{\"var\":\"" + flag + "\"},true]}"), Next = yes, Label = "需要" }],
        Else = no
    };

    private static WorkflowNode QtnStep(string id, string name, string variable, string next) => new()
    {
        Id = id,
        Type = NodeType.Approval,
        Name = name,
        SignMode = SignMode.Or,
        Approvers = [new ApproverSpec { Type = ApproverKind.Variable, Value = variable }],
        OnApproved = next,
        OnRejected = "rejected",
        AllowReturn = false,
        AllowSelfApproval = false,
        ExcludePriorApprovers = true,
        AllowAddSign = false,
        AllowTransfer = false
    };

    private static WorkflowNode CrStep(string id, string name, string variable, string next) => new()
    {
        Id = id,
        Type = NodeType.Approval,
        Name = name,
        SignMode = SignMode.Or,
        Approvers = [new ApproverSpec { Type = ApproverKind.Variable, Value = variable }],
        OnApproved = next,
        OnRejected = "rejected",
        AllowReturn = false,
        AllowSelfApproval = true,
        ExcludePriorApprovers = true,
        AllowAddSign = false,
        AllowTransfer = false
    };

    /// <summary>合約核決：PM（任一人）→ 法務（needsLegal 時）→ 高階主管（任一人）；同一人不得核決多關</summary>
    public static WorkflowModel PmsContractApproval() => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Name = "送審", Next = "pm" },
            Step("pm", "PM 初審（駁回＝退回談判）", "pmApprovers", next: "check"),
            new WorkflowNode
            {
                Id = "check", Type = NodeType.Condition, Name = "是否需法務審核",
                Branches = [new ConditionBranch { When = System.Text.Json.Nodes.JsonNode.Parse("""{"==":[{"var":"needsLegal"},true]}"""), Next = "legal", Label = "需法務" }],
                Else = "exec"
            },
            Step("legal", "法務審核（駁回＝退回談判）", "legalApprovers", next: "exec"),
            Step("exec", "高階主管核決（駁回＝否決，合約取消）", "execApprovers", next: "approved"),
            new WorkflowNode { Id = "approved", Type = NodeType.End, Name = "核決通過", Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "rejected", Type = NodeType.End, Name = "未通過", Outcome = ProcessStatus.Rejected }
        ]
    };

    private static WorkflowNode Step(string id, string name, string variable, string next) => new()
    {
        Id = id,
        Type = NodeType.Approval,
        Name = name,
        SignMode = SignMode.Or,
        Approvers = [new ApproverSpec { Type = ApproverKind.Variable, Value = variable }],
        OnApproved = next,
        OnRejected = "rejected",
        AllowReturn = false,
        ExcludePriorApprovers = true,
        AllowAddSign = false,
        AllowTransfer = false
    };

    /// <summary>單關主管核准範本（直屬主管；找不到時由系統管理員接手）</summary>
    public static WorkflowModel SingleManagerApproval(string stepName, string approvedName) => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Name = "送審", Next = "review" },
            new WorkflowNode
            {
                Id = "review",
                Type = NodeType.Approval,
                Name = stepName,
                SignMode = SignMode.Single,
                Approvers = [new ApproverSpec { Type = ApproverKind.InitiatorManager, Level = 1 }],
                OnApproved = "approved",
                OnRejected = "rejected",
                AllowReturn = false
            },
            new WorkflowNode { Id = "approved", Type = NodeType.End, Name = approvedName, Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "rejected", Type = NodeType.End, Name = "駁回", Outcome = ProcessStatus.Rejected }
        ]
    };

    public static WorkflowModel DfmVersionApproval() => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Name = "送審", Next = "review" },
            new WorkflowNode
            {
                Id = "review",
                Type = NodeType.Approval,
                Name = "主管核准",
                SignMode = SignMode.Single,
                Approvers = [new ApproverSpec { Type = ApproverKind.InitiatorManager, Level = 1 }],
                OnApproved = "approved",
                OnRejected = "rejected",
                AllowReturn = false
            },
            new WorkflowNode { Id = "approved", Type = NodeType.End, Name = "核准發佈", Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "rejected", Type = NodeType.End, Name = "駁回", Outcome = ProcessStatus.Rejected }
        ]
    };
}
