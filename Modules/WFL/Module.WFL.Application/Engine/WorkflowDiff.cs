using System.Text.Json;
using System.Text.Json.Nodes;
using SGS.Modules.WFL.Application.Contracts;

namespace SGS.Modules.WFL.Application.Engine;

/// <summary>流程定義版本差異（純函式）：以節點代碼配對，逐欄位比對新增、移除與變更。</summary>
public static class WorkflowDiff
{
    public static IReadOnlyList<DefinitionDiffItemDto> Compare(WorkflowModel from, WorkflowModel to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        var result = new List<DefinitionDiffItemDto>();

        foreach (var node in to.Nodes.Where(n => from.Find(n.Id) is null))
            result.Add(new DefinitionDiffItemDto("Added", node.Id, node.Name, [$"新增 {node.Type} 節點"]));
        foreach (var node in from.Nodes.Where(n => to.Find(n.Id) is null))
            result.Add(new DefinitionDiffItemDto("Removed", node.Id, node.Name, [$"移除 {node.Type} 節點"]));

        foreach (var after in to.Nodes)
        {
            if (from.Find(after.Id) is not { } before) continue;
            var changes = Fields(before, after);
            if (changes.Count > 0) result.Add(new DefinitionDiffItemDto("Changed", after.Id, after.Name ?? before.Name, changes));
        }

        return result.OrderBy(r => r.Kind == "Added" ? 0 : r.Kind == "Changed" ? 1 : 2).ThenBy(r => r.NodeId, StringComparer.Ordinal).ToList();
    }

    private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static List<string> Fields(WorkflowNode before, WorkflowNode after)
    {
        var a = JsonSerializer.SerializeToNode(before, WorkflowModel.JsonOptions) as JsonObject ?? new JsonObject();
        var b = JsonSerializer.SerializeToNode(after, WorkflowModel.JsonOptions) as JsonObject ?? new JsonObject();
        var changes = new List<string>();
        foreach (var key in a.Select(kv => kv.Key).Union(b.Select(kv => kv.Key)).Where(k => k != "id").OrderBy(k => k, StringComparer.Ordinal))
        {
            var left = a[key]?.ToJsonString(Plain);
            var right = b[key]?.ToJsonString(Plain);
            if (left == right) continue;
            changes.Add($"{key}：{Clip(left)} → {Clip(right)}");
        }

        return changes;
    }

    private static string Clip(string? json) =>
        json is null ? "（無）" : json.Length > 80 ? json[..80] + "…" : json;
}
