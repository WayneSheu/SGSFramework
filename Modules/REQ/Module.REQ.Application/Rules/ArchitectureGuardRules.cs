using System.Text.Json.Nodes;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGSFramework.DynamicForms.Logic;

namespace SGS.Modules.REQ.Application.Rules;

/// <summary>
/// 架構防呆（符號層，確定性）：以共用 JSON Logic 引擎評估六大維度與條目的組合。規則以 JSON 定義、與程式邏輯分離，
/// 新增規則只需在 <see cref="Definitions"/> 加一筆。Error 級會阻擋送審，Warning 級僅提示。
/// <para>評估資料：<c>{ dim: { execution_mode: ["…"], … }, items: [{ category, moscow, text(小寫) }] }</c>。</para>
/// </summary>
public static class ArchitectureGuardRules
{
    public const string Error = "error";
    public const string Warning = "warning";

    public sealed record GuardDefinition(string Code, string Severity, string Message, string LogicJson);

    /// <summary>雲端模型／公有雲服務關鍵字（小寫比對）。</summary>
    private static readonly string[] CloudKeywords =
        ["openai", "azure openai", "chatgpt", "gemini", "claude api", "bedrock", "vertex ai", "公有雲 api", "雲端模型", "雲端 llm"];

    public static IReadOnlyList<GuardDefinition> Definitions { get; } =
    [
        new("REQ.GUARD.ONPREM_CLOUD_MODEL", Error,
            "部署環境為完全地端隔離（On-Premise），但需求條目提及雲端模型或公有雲 AI 服務；請改為地端模型或調整部署維度。",
            $$"""
            {"and":[
              {"in":["on_premise",{"var":"dim.deployment_env"}]},
              {"some":[{"var":"items"},{"or":[{{string.Join(",", CloudKeywords.Select(k => $"{{\"in\":[\"{k}\",{{\"var\":\"text\"}}]}}"))}}]}]}
            ]}
            """),
        new("REQ.GUARD.STRICT_TENANT_ISOLATION", Warning,
            "多租戶為商業級嚴格多租戶，但沒有描述租戶資料隔離的非功能需求（NFR）。",
            """
            {"and":[
              {"in":["strict_multi_tenant",{"var":"dim.multi_tenancy"}]},
              {"none":[{"var":"items"},{"and":[{"==":[{"var":"category"},"NFR"]},{"or":[{"in":["隔離",{"var":"text"}]},{"in":["tenant",{"var":"text"}]},{"in":["租戶",{"var":"text"}]}]}]}]}
            ]}
            """),
        new("REQ.GUARD.REALTIME_LATENCY", Warning,
            "執行模式為即時串流，但沒有定義延遲或回應時間的非功能需求（NFR）。",
            """
            {"and":[
              {"in":["realtime_streaming",{"var":"dim.execution_mode"}]},
              {"none":[{"var":"items"},{"and":[{"==":[{"var":"category"},"NFR"]},{"or":[{"in":["延遲",{"var":"text"}]},{"in":["latency",{"var":"text"}]},{"in":["回應時間",{"var":"text"}]},{"in":["秒",{"var":"text"}]}]}]}]}
            ]}
            """),
        new("REQ.GUARD.COMMERCIAL_SINGLE_TENANT", Warning,
            "專案性質為對外商業化產品，但多租戶設定為單一租戶；請確認授權與部署模式。",
            """
            {"and":[
              {"in":["commercial_product",{"var":"dim.project_nature"}]},
              {"in":["single_tenant",{"var":"dim.multi_tenancy"}]}
            ]}
            """),
        new("REQ.GUARD.MUST_HIGHLY_AMBIGUOUS", Warning,
            "有 Must 條目模糊度達 4 以上，報價風險高；建議先完成澄清。",
            """
            {"some":[{"var":"items"},{"and":[{"==":[{"var":"moscow"},"Must"]},{">=":[{"var":"ambiguity"},4]}]}]}
            """)
    ];

    private static readonly IReadOnlyList<(GuardDefinition Def, JsonNode? Logic)> Compiled =
        Definitions.Select(d => (d, JsonNode.Parse(d.LogicJson))).ToList();

    public static JsonObject BuildData(RequirementDimensions dims, IEnumerable<RequirementItem> items)
    {
        ArgumentNullException.ThrowIfNull(dims);
        var dim = new JsonObject();
        foreach (var (key, value) in dims.All())
            dim[key] = new JsonArray(value.Values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

        var itemArray = new JsonArray(items.Select(i => (JsonNode?)new JsonObject
        {
            ["category"] = i.Category.ToString(),
            ["moscow"] = i.MoscowPriority.ToString(),
            ["ambiguity"] = (int)i.AmbiguityScore,
            ["text"] = $"{i.Title}\n{i.Description}".ToLowerInvariant()
        }).ToArray());

        return new JsonObject { ["dim"] = dim, ["items"] = itemArray };
    }

    public static IReadOnlyList<GuardFindingDto> Evaluate(RequirementDimensions dims, IEnumerable<RequirementItem> items)
    {
        var data = BuildData(dims, items);
        var findings = new List<GuardFindingDto>();
        foreach (var (def, logic) in Compiled)
        {
            bool hit;
            try
            {
                hit = JsonLogic.Truthy(logic, data);
            }
            catch (JsonLogicException)
            {
                // 規則本身錯誤不應阻擋業務；以警告呈現
                findings.Add(new GuardFindingDto(def.Code, Warning, $"防呆規則 {def.Code} 無法評估。"));
                continue;
            }
            if (hit) findings.Add(new GuardFindingDto(def.Code, def.Severity, def.Message));
        }
        return findings;
    }
}
