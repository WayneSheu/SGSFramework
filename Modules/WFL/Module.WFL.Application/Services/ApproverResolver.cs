using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Application.Rules;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>解析出的簽核人（含生效代理人）</summary>
public sealed record ResolvedApprover(string UserId, string? ProxyUserId);

/// <param name="Approvers">去重後的簽核人（依設定順序；順序會簽時即為簽核順序）</param>
/// <param name="Warnings">解析過程的警告（例如找不到主管、循環代理、退回系統管理員）</param>
public sealed record ApproverResolution(IReadOnlyList<ResolvedApprover> Approvers, IReadOnlyList<string> Warnings);

/// <summary>簽核節點的解析情境</summary>
public sealed record ResolveContext(string InitiatorUserId, string BusinessModule, JsonNode? Variables, Guid? ProcessId = null);

/// <summary>
/// 簽核人解析（策略模式）：指定人員 / 角色 / 申請人主管鏈 / 部門主管 / 核決矩陣 → 職責分離排除申請人 → 鏈式代理。
/// 全部策略都解析不到人時退回系統管理員並記錄警告，確保流程不會卡在無人可簽的關卡。
/// </summary>
public sealed class ApproverResolver(
    WFLDbContext db,
    IOrgHierarchyReader org,
    IUserDirectory users,
    TimeProvider clock)
{
    public async Task<ApproverResolution> ResolveAsync(WorkflowNode node, ResolveContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(context);

        var warnings = new List<string>();
        var candidates = new List<string>();
        ManagerChain? chain = null;

        async Task<ManagerChain> ChainAsync()
        {
            chain ??= await org.GetManagerChainAsync(context.InitiatorUserId, ct).ConfigureAwait(false);
            return chain;
        }

        foreach (var spec in node.Approvers)
        {
            switch (spec.Type)
            {
                case ApproverKind.User:
                    if (!string.IsNullOrWhiteSpace(spec.Value))
                    {
                        if (await users.IsActiveUserAsync(spec.Value, ct).ConfigureAwait(false)) candidates.Add(spec.Value);
                        else warnings.Add($"指定簽核人 {spec.Value} 不存在或已停用。");
                    }

                    break;

                case ApproverKind.Role:
                    if (!string.IsNullOrWhiteSpace(spec.Value))
                    {
                        var members = await users.GetUsersInRoleAsync(spec.Value, ct).ConfigureAwait(false);
                        if (members.Count == 0) warnings.Add($"角色「{spec.Value}」沒有可簽核的成員。");
                        candidates.AddRange(members);
                    }

                    break;

                case ApproverKind.InitiatorManager:
                {
                    var effective = ApproverSelection.EffectiveChain((await ChainAsync().ConfigureAwait(false)).Entries, context.InitiatorUserId);
                    var manager = ApproverSelection.ManagerAtLevel(effective, spec.Level);
                    if (manager is null) warnings.Add($"申請人主管鏈找不到第 {spec.Level} 層主管（請確認主要實驗室與部門主管設定）。");
                    else candidates.Add(manager.Value.ManagerUserId);
                    break;
                }

                case ApproverKind.DeptManager:
                    if (int.TryParse(spec.Value, out var orgId))
                    {
                        var manager = await org.GetDeptManagerAsync(orgId, ct).ConfigureAwait(false);
                        if (manager is null) warnings.Add($"組織 {orgId} 未設定部門主管。");
                        else candidates.Add(manager);
                    }

                    break;

                case ApproverKind.Variable:
                    foreach (var id in ReadIds(context.Variables, spec.Value))
                    {
                        if (await users.IsActiveUserAsync(id, ct).ConfigureAwait(false)) candidates.Add(id);
                        else warnings.Add($"流程變數 {spec.Value} 內的簽核人 {id} 不存在或已停用。");
                    }

                    break;

                case ApproverKind.AmountMatrix:
                {
                    var resolved = await ResolveByMatrixAsync(spec, context, await ChainAsync().ConfigureAwait(false), warnings, ct).ConfigureAwait(false);
                    if (resolved is not null) candidates.Add(resolved);
                    break;
                }
            }
        }

        var distinct = candidates.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // 流程變數 allowSelfApproval = true 時放寬申請人限制（例如業務模組的系統配置停用了職責分離）
        var allowSelf = node.AllowSelfApproval || ReadBool(context.Variables, "allowSelfApproval");

        // 同一人不得簽核多個關卡（排除已在先前關卡決議過的人）
        if (node.ExcludePriorApprovers && context.ProcessId is { } processId && !ReadBool(context.Variables, "allowRepeatApprover"))
        {
            var prior = await PriorDecidersAsync(processId, ct).ConfigureAwait(false);
            var before = distinct.Count;
            distinct.RemoveAll(prior.Contains);
            if (distinct.Count < before) warnings.Add("已依職責分離排除先前關卡的簽核人。");
        }

        // 職責分離：申請人不得簽核自己的單
        if (!allowSelf)
        {
            var before = distinct.Count;
            distinct.RemoveAll(c => string.Equals(c, context.InitiatorUserId, StringComparison.OrdinalIgnoreCase));
            if (distinct.Count < before) warnings.Add("已依職責分離排除申請人本人。");
        }

        if (distinct.Count == 0)
        {
            var admins = (await users.GetSystemAdminsAsync(ct).ConfigureAwait(false))
                .Where(a => allowSelf || !string.Equals(a, context.InitiatorUserId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (admins.Count > 0)
            {
                warnings.Add($"關卡「{node.Name ?? node.Id}」解析不到簽核人，已改由系統管理員處理。");
                distinct.AddRange(admins);
            }
        }

        var approvers = await ApplyProxiesAsync(distinct, context.BusinessModule, warnings, ct).ConfigureAwait(false);
        return new ApproverResolution(approvers, warnings);
    }

    private async Task<string?> ResolveByMatrixAsync(ApproverSpec spec, ResolveContext context, ManagerChain chain, List<string> warnings, CancellationToken ct)
    {
        var businessType = string.IsNullOrWhiteSpace(spec.Value) ? ReadString(context.Variables, "businessType") : spec.Value;
        var amount = ReadDecimal(context.Variables, "amount");
        if (string.IsNullOrWhiteSpace(businessType) || amount is null)
        {
            warnings.Add("核決矩陣需要流程變數 amount 與單據類型（businessType）。");
            return null;
        }

        var rules = await db.ApprovalMatrix.AsNoTracking()
            .Where(r => r.BusinessType == businessType)
            .Select(r => new MatrixRule(r.BusinessType, r.OrganizationId, r.MinAmount, r.MaxAmount, r.RequiredJobLevel))
            .ToListAsync(ct).ConfigureAwait(false);

        var rule = ApproverSelection.PickMatrixRule(rules, businessType, chain.OrganizationIdsNearestFirst, amount.Value);
        if (rule is null)
        {
            warnings.Add($"核決矩陣找不到 {businessType} 金額 {amount:N0} 的適用規則。");
            return null;
        }

        var effective = ApproverSelection.EffectiveChain(chain.Entries, context.InitiatorUserId);
        var hit = ApproverSelection.FirstWithJobLevel(effective, rule.Value.RequiredJobLevel);
        if (hit is null)
        {
            warnings.Add($"主管鏈中找不到職級 ≥ {rule.Value.RequiredJobLevel} 的核決主管。");
            return null;
        }

        return hit.Value.ManagerUserId;
    }

    /// <summary>為指定人員解析目前生效的代理人（加簽、轉辦、升級建立待辦時使用）</summary>
    public Task<IReadOnlyList<ResolvedApprover>> ResolveProxiesAsync(IReadOnlyList<string> userIds, string module, List<string> warnings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        ArgumentNullException.ThrowIfNull(warnings);
        return ApplyProxiesAsync(userIds, module, warnings, ct);
    }

    private async Task<IReadOnlyList<ResolvedApprover>> ApplyProxiesAsync(IReadOnlyList<string> approvers, string module, List<string> warnings, CancellationToken ct)
    {
        if (approvers.Count == 0) return [];

        var now = clock.GetUtcNow();
        // 一次載入目前生效中的代理（鏈式代理需要其他人的設定，因此不只篩選簽核人）
        var periods = await db.UserProxies.AsNoTracking()
            .Where(p => p.IsActive && p.StartAtUtc <= now && p.EndAtUtc > now)
            .Select(p => new ProxyPeriod(p.PrincipalUserId, p.ProxyUserId, p.ScopeModule, p.StartAtUtc, p.EndAtUtc, p.IsActive))
            .ToListAsync(ct).ConfigureAwait(false);

        var result = new List<ResolvedApprover>(approvers.Count);
        foreach (var approver in approvers)
        {
            var resolution = ProxyChainResolver.Resolve(approver, module, now, periods);
            if (resolution.Warning is not null) warnings.Add(resolution.Warning);
            result.Add(new ResolvedApprover(approver, resolution.ProxyUserId));
        }

        return result;
    }

    /// <summary>讀取流程變數中的使用者 Id 清單（接受字串陣列或單一字串）</summary>
    public static IReadOnlyList<string> ReadIds(JsonNode? variables, string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || variables is not JsonObject obj || !obj.TryGetPropertyValue(name, out var v) || v is null) return [];
        if (v is JsonArray arr)
        {
            return arr.Select(x => x is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : null)
                .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s ?? string.Empty).ToList();
        }

        return v is JsonValue single && single.TryGetValue<string>(out var one) && !string.IsNullOrWhiteSpace(one) ? [one] : [];
    }

    /// <summary>本流程中已有決議（同意或駁回）的使用者（含尚未存檔的變更）</summary>
    private async Task<HashSet<string>> PriorDecidersAsync(Guid processId, CancellationToken ct)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var saved = await db.Tasks.AsNoTracking()
            .Where(t => t.ProcessId == processId && (t.Action == TaskAction.Approved || t.Action == TaskAction.Rejected))
            .Select(t => new { t.AssigneeUserId, t.ActualUserId }).ToListAsync(ct).ConfigureAwait(false);
        foreach (var t in saved)
        {
            set.Add(t.AssigneeUserId);
            if (t.ActualUserId is not null) set.Add(t.ActualUserId);
        }

        // 同一交易內剛決議、尚未寫入資料庫的待辦
        foreach (var t in db.Tasks.Local.Where(t => t.ProcessId == processId && t.Action is TaskAction.Approved or TaskAction.Rejected))
        {
            set.Add(t.AssigneeUserId);
            if (t.ActualUserId is not null) set.Add(t.ActualUserId);
        }

        return set;
    }

    internal static bool ReadBool(JsonNode? variables, string name) =>
        variables is JsonObject obj && obj.TryGetPropertyValue(name, out var v) && v is JsonValue jv
        && ((jv.TryGetValue<bool>(out var b) && b) || (jv.TryGetValue<string>(out var s) && bool.TryParse(s, out var parsed) && parsed));

    internal static string? ReadString(JsonNode? variables, string name) =>
        variables is JsonObject obj && obj.TryGetPropertyValue(name, out var v) && v is JsonValue jv
            ? jv.ToString()
            : null;

    internal static decimal? ReadDecimal(JsonNode? variables, string name)
    {
        if (variables is not JsonObject obj || !obj.TryGetPropertyValue(name, out var v) || v is not JsonValue jv) return null;
        if (jv.TryGetValue<decimal>(out var d)) return d;
        if (jv.TryGetValue<double>(out var dbl)) return (decimal)dbl;
        if (jv.TryGetValue<long>(out var l)) return l;
        return jv.TryGetValue<string>(out var s) && decimal.TryParse(s, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }
}
