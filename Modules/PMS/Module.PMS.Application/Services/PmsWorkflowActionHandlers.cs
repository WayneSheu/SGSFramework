using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGS.Modules.PMS.Infrastructure.Dbcontexts;
using SGS.Modules.PMS.Infrastructure.Entities;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.PMS.Application.Services;

/// <summary>
/// 業務動作 pms.risk.register：由流程自動在專案風險表登錄一筆風險（冪等）。
/// 參數 JSON：{"title":"…","level":"Low|Medium|High","mitigation":"…","ownerUserId":"guid"}；專案取流程變數 projectId，
/// 負責人依序取參數 ownerUserId、專案 PM、申請人（須為專案內部成員）。
/// 冪等：標題尾端附流程短碼，同專案同標題未作廢者視為已執行。
/// </summary>
public sealed class RiskRegisterActionHandler(PMSDbContext db, TimeProvider clock, ILogger<RiskRegisterActionHandler> logger) : IWorkflowActionHandler
{
    public string ActionKey => "pms.risk.register";

    private sealed record Args(string? Title, RiskLevel? Level, string? Mitigation, Guid? OwnerUserId);

    public async Task<WorkflowActionResult> ExecuteAsync(WorkflowActionContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var projectId = WorkflowVariableReader.Guid(context.Variables, "projectId");
        if (projectId is null) return WorkflowActionResult.Fail("流程變數缺少 projectId。");

        Args? args;
        try
        {
            args = string.IsNullOrWhiteSpace(context.Argument)
                ? new Args(null, null, null, null)
                : JsonSerializer.Deserialize<Args>(context.Argument, new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
                });
        }
        catch (JsonException)
        {
            return WorkflowActionResult.Fail("動作參數不是有效的 JSON。");
        }

        if (args is null) return WorkflowActionResult.Fail("動作參數無法解析。");

        var members = await db.ProjectMembers.AsNoTracking().Where(m => m.ProjectId == projectId)
            .Select(m => new { m.UserId, m.RaciRole }).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (members.Count == 0) return WorkflowActionResult.Fail("找不到專案或專案沒有成員。");

        Guid? owner = args.OwnerUserId;
        if (owner is null)
        {
            owner = members.Where(m => m.RaciRole == RaciRole.Pm).Select(m => (Guid?)m.UserId).FirstOrDefault();
            if (owner is null && Guid.TryParse(context.InitiatorUserId, out var initiator)) owner = initiator;
        }

        if (owner is null || !members.Any(m => m.UserId == owner && m.RaciRole != RaciRole.Stakeholder))
            return WorkflowActionResult.Fail("找不到合適的風險負責人（須為專案內部成員）。");

        var suffix = $"（流程 {context.ProcessId.ToString("N")[..8]}）";
        var baseTitle = (string.IsNullOrWhiteSpace(args.Title) ? "流程自動登錄風險" : args.Title.Trim());
        var title = baseTitle.Length + suffix.Length > 200 ? baseTitle[..(200 - suffix.Length)] + suffix : baseTitle + suffix;

        var exists = await db.RiskItems.AsNoTracking()
            .AnyAsync(r => r.ProjectId == projectId && r.Title == title && !r.IsVoided, cancellationToken).ConfigureAwait(false);
        if (exists) return WorkflowActionResult.Ok("風險已登錄（重複執行已略過）。");

        db.RiskItems.Add(new RiskItem
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId.Value,
            Title = title,
            Level = args.Level ?? RiskLevel.Medium,
            Status = RiskStatus.Open,
            Mitigation = string.IsNullOrWhiteSpace(args.Mitigation) ? null : args.Mitigation.Trim(),
            OwnerUserId = owner.Value,
            CreatedBy = "workflow",
            CreatedAtUtc = clock.GetUtcNow()
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("[PMS] 流程 {ProcessId} 已登錄專案風險。", context.ProcessId);
        return WorkflowActionResult.Ok("已登錄專案風險。");
    }
}
