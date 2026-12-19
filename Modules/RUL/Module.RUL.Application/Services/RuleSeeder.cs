using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.RUL.Infrastructure.Dbcontexts;
using SGS.Modules.RUL.Infrastructure.Entities;
using SGSFramework.Core.Rules;

namespace SGS.Modules.RUL.Application.Services;

/// <summary>
/// 預設規則種子（以名稱判斷、只在不存在時建立）：由系統自動核准（Version 1，ApprovedBy = system），
/// 之後的修改仍須經 Maker-Checker。管理者停用或修改後，啟動時不會被覆蓋。
/// </summary>
public static class RuleSeeder
{
    public const string SystemActor = "system";

    public const string MoMembersOnlyName = "全區實驗室管理員僅能維護自己的成員";

    public const string MaRegionMembersOnlyName = "各區實驗室管理員僅能維護同區域實驗室的成員";

    public const string MeLabReportAccessName = "ME實驗室報表僅限ME類別實驗室";
    public const string MeReportCategoryAccessName = "ME實驗室報表類別授權（ENV／ISO14064／CARBON）";

    public const string RiskOwnerOnlyName = "風險檢視者僅能查看自己負責的風險";

    public const string NoSelfRolesName = "不得指派自己的角色";
    public const string NoSelfPermissionsName = "不得指派自己的直接權限";
    public const string GrantCeilingName = "不得授與超過自己的權限";

    public static async Task SeedAsync(RULDbContext db, TimeProvider clock, CancellationToken ct = default)
    {
        await EnsureAsync(db, clock, new RuleDefinition
        {
            Name = MoMembersOnlyName,
            Description = "使用者管理：全區實驗室管理員（MO）只能看到並維護與自己歸屬同一上層類別（例：ME）底下所有區域實驗室的成員（含自己）；其他角色與系統管理員不受影響。",
            Domain = RuleDomain.Permission,
            Kind = RuleKind.Row,
            TargetEntity = "ApplicationUser",
            RoleName = "全區實驗室管理員",
            ConditionExpr = "user.MemberUserIds.Contains(row.Id)",
            ReadAccess = FieldAccessLevel.Allow,
            WriteAccess = FieldAccessLevel.Allow,
            Priority = 100
        }, ct).ConfigureAwait(false);

        // 各區實驗室管理員（MA）：與 MO 規則相同，但成員範圍限縮為「同一區域實驗室」
        await EnsureAsync(db, clock, new RuleDefinition
        {
            Name = MaRegionMembersOnlyName,
            Description = "使用者管理：各區實驗室管理員（MA）只能看到並維護與自己歸屬同一區域實驗室的成員（含自己）；其他角色與系統管理員不受影響。",
            Domain = RuleDomain.Permission,
            Kind = RuleKind.Row,
            TargetEntity = "ApplicationUser",
            RoleName = "各區實驗室管理員",
            ConditionExpr = "user.RegionMemberUserIds.Contains(row.Id)",
            ReadAccess = FieldAccessLevel.Allow,
            WriteAccess = FieldAccessLevel.Allow,
            Priority = 100
        }, ct).ConfigureAwait(false);

        // 端點存取：ME 實驗室報表只允許 ME 類別的實驗室（取代 [RequireLaboratory("ME")] 寫死的類別）。
        // 比對語意與舊行為相同：Category、DepartmentCode 相符，或 Code 以類別開頭；實驗室須為啟用。
        await EnsureAsync(db, clock, new RuleDefinition
        {
            Name = MeLabReportAccessName,
            Description = "ME 實驗室報表（ORG.MELABORATORYREPORT）僅允許 ME 類別的實驗室使用；目前實驗室類別不符時拒絕。停用或刪除所有此鍵規則會使該功能一律拒絕（fail-closed）。",
            Domain = RuleDomain.EndpointAccess,
            Kind = RuleKind.Access,
            TargetEntity = "LaboratoryContext",
            FieldName = "ORG.MELABORATORYREPORT",
            RoleName = "GlobalPolicy",
            ConditionExpr = "target.IsActive && (target.Category == \"ME\" || target.DepartmentCode == \"ME\" || (target.Code != null && target.Code.StartsWith(\"ME\")))",
            OutputPayload = "{\"errorMessage\":\"實驗室類別未符合當前功能操作的授權要求範圍。\"}",
            ReadAccess = FieldAccessLevel.Allow,
            WriteAccess = FieldAccessLevel.Deny,
            Priority = 100
        }, ct).ConfigureAwait(false);

        // 報告類別端點：ME 實驗室報表「依類別查詢」需具 ENV／ISO14064／CARBON 任一類別的檢視授權（取代 [RequireReportCategory] 寫死的類別）。
        // 語意與舊行為相同：超級管理員通過；否則該類別須為實驗室承作且使用者具檢視授權（類別集合不分大小寫）。
        await EnsureAsync(db, clock, new RuleDefinition
        {
            Name = MeReportCategoryAccessName,
            Description = "ME 實驗室報表『依類別查詢』（ORG.MELABORATORYREPORT.CATEGORY）需具 ENV、ISO14064 或 CARBON 任一類別的檢視授權，且目前實驗室須承作該類別；超級管理員通過。停用或刪除所有此鍵規則會使該端點一律拒絕（fail-closed）。",
            Domain = RuleDomain.EndpointAccess,
            Kind = RuleKind.Access,
            TargetEntity = "ReportCategoryAccessContext",
            FieldName = "ORG.MELABORATORYREPORT.CATEGORY",
            RoleName = "GlobalPolicy",
            ConditionExpr = "target.IsSuperAdmin || target.AuthorizedCategories.Contains(\"ENV\") || target.AuthorizedCategories.Contains(\"ISO14064\") || target.AuthorizedCategories.Contains(\"CARBON\")",
            OutputPayload = "{\"errorMessage\":\"不具此報告類別於目前實驗室之授權，或該實驗室未承作此類別。\"}",
            ReadAccess = FieldAccessLevel.Allow,
            WriteAccess = FieldAccessLevel.Deny,
            Priority = 100
        }, ct).ConfigureAwait(false);

        // PMS 專案風險（列級過濾）：「風險檢視者」角色只能查看自己負責的風險（RiskService 經 IRuleEngine.ApplyRowSecurity 套用）。
        // 此角色非系統預設角色，由管理者建立並指派給使用者後規則才生效；系統管理員不受限。
        await EnsureAsync(db, clock, new RuleDefinition
        {
            Name = RiskOwnerOnlyName,
            Description = "專案風險管理：具「風險檢視者」角色者僅能查看自己負責的風險（列級過濾）；系統管理員不受限。此角色需由管理者建立並指派後生效。",
            Domain = RuleDomain.Permission,
            Kind = RuleKind.Row,
            TargetEntity = "RiskItem",
            RoleName = "風險檢視者",
            ConditionExpr = "row.OwnerUserId == user.UserGuid || user.IsAdmin",
            ReadAccess = FieldAccessLevel.Allow,
            WriteAccess = FieldAccessLevel.Allow,
            Priority = 100
        }, ct).ConfigureAwait(false);

        // 授權上限：指派角色／直接權限時，只能授與自己已擁有的權限（系統管理員不受限）。
        // 欄位 GrantBeyondOwn 寫入 ForceDeny＝啟用檢查；經審批停用此規則即不檢查。
        await EnsureAsync(db, clock, new RuleDefinition
        {
            Name = GrantCeilingName,
            Description = "指派使用者角色、直接權限、實驗室專屬權限時，不得授與超過自己所擁有的權限；系統管理員不受限。停用本規則即不檢查。",
            Domain = RuleDomain.Permission,
            Kind = RuleKind.Column,
            TargetEntity = "ApplicationUser",
            FieldName = "GrantBeyondOwn",
            RoleName = "GlobalPolicy",
            ConditionExpr = "!user.IsAdmin",
            OutputPayload = "{\"errorMessage\":\"依動態規則，您不得授與超過自己所擁有的權限。\"}",
            ReadAccess = FieldAccessLevel.Allow,
            WriteAccess = FieldAccessLevel.ForceDeny,
            Priority = 900
        }, ct).ConfigureAwait(false);

        // 職責分離：任何人都不得變更自己的角色與直接權限（Column 規則，寫入 ForceDeny）。
        // 在角色權限 Maker-Checker 停用時仍可擋住自我授權；需例外時由管理者經審批停用規則。
        foreach (var (name, field, desc) in new[]
        {
            (NoSelfRolesName, "Roles", "使用者不得指派或變更自己的角色。"),
            (NoSelfPermissionsName, "DirectPermissions", "使用者不得指派或變更自己的直接權限（含實驗室專屬權限）。")
        })
        {
            await EnsureAsync(db, clock, new RuleDefinition
            {
                Name = name,
                Description = desc,
                Domain = RuleDomain.Permission,
                Kind = RuleKind.Column,
                TargetEntity = "ApplicationUser",
                FieldName = field,
                RoleName = "GlobalPolicy",
                ConditionExpr = "target.Id == user.UserGuid",
                OutputPayload = "{\"errorMessage\":\"依動態規則，您不得變更此使用者的角色或直接權限（例如不可指派給自己）。\"}",
                ReadAccess = FieldAccessLevel.Allow,
                WriteAccess = FieldAccessLevel.ForceDeny,
                Priority = 1000
            }, ct).ConfigureAwait(false);
        }
    }

    private static async Task EnsureAsync(RULDbContext db, TimeProvider clock, RuleDefinition rule, CancellationToken ct)
    {
        if (await db.Rules.AnyAsync(r => r.Name == rule.Name, ct).ConfigureAwait(false)) return;

        var now = clock.GetUtcNow();
        rule.Status = RuleStatus.Active;
        rule.Version = 1;
        rule.CreatedBy = SystemActor;
        rule.CreatedAtUtc = now;
        db.Rules.Add(rule);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        db.Versions.Add(new RuleVersion
        {
            RuleId = rule.Id,
            Version = 1,
            SnapshotJson = JsonSerializer.Serialize(RuleAdminService.ToInput(rule), RuleAdminService.Json),
            ApprovedBy = SystemActor,
            CreatedBy = SystemActor,
            CreatedAtUtc = now
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
