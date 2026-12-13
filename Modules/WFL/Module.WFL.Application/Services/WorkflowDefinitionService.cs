using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Infrastructure.Configurations;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>
/// 流程定義版本管理（Maker-Checker）：草稿 → 送審 → 他人核准發佈；發佈後內容不可變，舊發佈版自動封存。
/// 同一定義鍵同時只允許一個未結（草稿 / 待審 / 駁回）版本；在途流程固定使用起單時的版本。
/// </summary>
public sealed class WorkflowDefinitionService(
    WFLDbContext db,
    TimeProvider clock,
    ILogger<WorkflowDefinitionService> logger)
{
    private static readonly DefinitionStatus[] OpenStatuses = [DefinitionStatus.Draft, DefinitionStatus.PendingApproval, DefinitionStatus.Rejected];

    public static ValidationResultDto ValidateJson(string? json)
    {
        var model = WorkflowModel.TryParse(json, out var parseError);
        if (model is null) return new ValidationResultDto(false, [parseError ?? "流程定義無法解析。"]);
        var errors = WorkflowDefinitionValidator.Validate(model);
        return new ValidationResultDto(errors.Count == 0, errors);
    }

    public async Task<WflPage<DefinitionSummaryDto>> SearchAsync(DefinitionSearchRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var page = Math.Max(1, request.Page);
        var size = Math.Clamp(request.PageSize, 1, 100);

        var q = db.Definitions.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var k = request.Keyword.Trim();
            q = q.Where(d => d.DefinitionKey.Contains(k) || d.Name.Contains(k));
        }

        if (request.Status is { } status) q = q.Where(d => d.Status == status);
        if (request.LatestOnly)
        {
            q = q.Where(d => d.Version == db.Definitions.Where(x => x.DefinitionKey == d.DefinitionKey).Max(x => x.Version));
        }

        var total = await q.CountAsync(ct).ConfigureAwait(false);
        var rows = await q.OrderBy(d => d.DefinitionKey).ThenByDescending(d => d.Version)
            .Skip((page - 1) * size).Take(size)
            .Select(d => new DefinitionSummaryDto(
                d.Id, d.DefinitionKey, d.Version, d.Name, d.BusinessModule, d.Status,
                d.SubmittedBy, d.SubmittedAtUtc, d.ReviewedBy, d.PublishedAtUtc, d.CreatedAtUtc,
                db.Definitions.Where(x => x.DefinitionKey == d.DefinitionKey && x.Status == DefinitionStatus.Published).Select(x => (int?)x.Version).FirstOrDefault()))
            .ToListAsync(ct).ConfigureAwait(false);
        return new WflPage<DefinitionSummaryDto>(rows, total, page, size);
    }

    public async Task<IReadOnlyList<DefinitionSummaryDto>> VersionsAsync(string definitionKey, CancellationToken ct) =>
        await db.Definitions.AsNoTracking()
            .Where(d => d.DefinitionKey == definitionKey)
            .OrderByDescending(d => d.Version)
            .Select(d => new DefinitionSummaryDto(
                d.Id, d.DefinitionKey, d.Version, d.Name, d.BusinessModule, d.Status,
                d.SubmittedBy, d.SubmittedAtUtc, d.ReviewedBy, d.PublishedAtUtc, d.CreatedAtUtc, null))
            .ToListAsync(ct).ConfigureAwait(false);

    public async Task<Result<DefinitionDto>> GetAsync(Guid id, CancellationToken ct)
    {
        var d = await db.Definitions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        return d is null ? Result.Failure<DefinitionDto>(NotFound()) : Result.Success(ToDto(d));
    }

    /// <summary>建立草稿：新定義鍵為第 1 版；既有定義鍵則以最新版本號 + 1 建立新版本</summary>
    /// <summary>兩個版本的差異（同一定義鍵）</summary>
    public async Task<Result<DefinitionDiffDto>> DiffAsync(Guid fromId, Guid toId, CancellationToken ct)
    {
        var rows = await db.Definitions.AsNoTracking().Where(d => d.Id == fromId || d.Id == toId)
            .Select(d => new { d.Id, d.DefinitionKey, d.Version, d.DefinitionJson }).ToListAsync(ct).ConfigureAwait(false);
        var from = rows.FirstOrDefault(r => r.Id == fromId);
        var to = rows.FirstOrDefault(r => r.Id == toId);
        if (from is null || to is null) return Result.Failure<DefinitionDiffDto>(Error.NotFound("WFL.DEF_NOT_FOUND", "找不到流程定義版本。"));
        if (!string.Equals(from.DefinitionKey, to.DefinitionKey, StringComparison.Ordinal))
            return Result.Failure<DefinitionDiffDto>(Error.Validation("WFL.DIFF_KEY", "只能比對同一定義鍵的版本。"));

        var a = WorkflowModel.TryParse(from.DefinitionJson, out _);
        var b = WorkflowModel.TryParse(to.DefinitionJson, out _);
        if (a is null || b is null) return Result.Failure<DefinitionDiffDto>(Error.Unexpected("WFL.MODEL", "流程定義內容無法解析。"));
        return Result.Success(new DefinitionDiffDto(from.DefinitionKey, from.Version, to.Version, WorkflowDiff.Compare(a, b)));
    }

    public async Task<Result<DefinitionDto>> CreateAsync(SaveDefinitionRequest request, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        var check = CheckFields(request);
        if (check is not null) return Result.Failure<DefinitionDto>(check);

        var key = request.DefinitionKey.Trim();
        if (await db.Definitions.AnyAsync(d => d.DefinitionKey == key && OpenStatuses.Contains(d.Status), ct).ConfigureAwait(false))
            return Result.Failure<DefinitionDto>(Error.Conflict("WFL.DEF_OPEN_VERSION", "此定義鍵已有未發佈的版本，請直接編修該版本。"));

        var maxVersion = await db.Definitions.Where(d => d.DefinitionKey == key).MaxAsync(d => (int?)d.Version, ct).ConfigureAwait(false) ?? 0;
        var entity = new WorkflowDefinition
        {
            Id = Guid.NewGuid(),
            DefinitionKey = key,
            Version = maxVersion + 1,
            Status = DefinitionStatus.Draft,
            CreatedBy = actor.Name,
            CreatedAtUtc = clock.GetUtcNow()
        };
        Apply(entity, request);
        db.Definitions.Add(entity);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ToDto(entity);
    }

    public async Task<Result<DefinitionDto>> UpdateAsync(Guid id, SaveDefinitionRequest request, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        var check = CheckFields(request);
        if (check is not null) return Result.Failure<DefinitionDto>(check);

        var entity = await db.Definitions.FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (entity is null) return Result.Failure<DefinitionDto>(NotFound());
        if (entity.Status is not (DefinitionStatus.Draft or DefinitionStatus.Rejected))
            return Result.Failure<DefinitionDto>(Error.Conflict("WFL.DEF_LOCKED", "只有草稿或已駁回的版本可以編修。"));
        if (!string.Equals(entity.DefinitionKey, request.DefinitionKey.Trim(), StringComparison.Ordinal))
            return Result.Failure<DefinitionDto>(Error.Validation("WFL.DEF_KEY_IMMUTABLE", "定義鍵建立後不可變更。"));

        if (request.RowVersion is { Length: > 0 }) db.Entry(entity).Property(x => x.RowVersion).OriginalValue = request.RowVersion;
        Apply(entity, request);
        entity.Status = DefinitionStatus.Draft;
        entity.UpdatedBy = actor.Name;
        entity.UpdatedAtUtc = clock.GetUtcNow();
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure<DefinitionDto>(Error.Conflict("WFL.CONCURRENCY", "此版本已被其他人修改，請重新載入。"));
        }

        return ToDto(entity);
    }

    public async Task<Result<DefinitionDto>> SubmitAsync(Guid id, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var entity = await db.Definitions.FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (entity is null) return Result.Failure<DefinitionDto>(NotFound());
        if (entity.Status is not (DefinitionStatus.Draft or DefinitionStatus.Rejected))
            return Result.Failure<DefinitionDto>(Error.Conflict("WFL.DEF_STATE", "只有草稿或已駁回的版本可以送審。"));

        var validation = ValidateJson(entity.DefinitionJson);
        if (!validation.IsValid)
            return Result.Failure<DefinitionDto>(ValidationError.FromErrors(validation.Errors.Select(e => Error.Validation("definitionJson", e)).ToList()));

        var now = clock.GetUtcNow();
        entity.Status = DefinitionStatus.PendingApproval;
        entity.SubmittedById = actor.UserId;
        entity.SubmittedBy = actor.Name;
        entity.SubmittedAtUtc = now;
        entity.ReviewedBy = entity.ReviewedById = entity.ReviewComment = null;
        entity.ReviewedAtUtc = null;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ToDto(entity);
    }

    public async Task<Result<DefinitionDto>> CancelSubmitAsync(Guid id, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var entity = await db.Definitions.FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (entity is null) return Result.Failure<DefinitionDto>(NotFound());
        if (entity.Status != DefinitionStatus.PendingApproval) return Result.Failure<DefinitionDto>(Error.Conflict("WFL.DEF_STATE", "只有待審核的版本可以撤回。"));
        if (!actor.IsWorkflowAdmin && !string.Equals(entity.SubmittedById, actor.UserId, StringComparison.OrdinalIgnoreCase))
            return Result.Failure<DefinitionDto>(Error.Forbidden("WFL.DEF_NOT_SUBMITTER", "只有送審者可以撤回。"));

        entity.Status = DefinitionStatus.Draft;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ToDto(entity);
    }

    /// <summary>核准發佈：不可核准自己送審的版本；原發佈版本封存（在途流程仍依原版本執行）</summary>
    public async Task<Result<DefinitionDto>> ApproveAsync(Guid id, ReviewRequest request, WflActor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);

        return await WflTransaction.RunAsync(db, async ct =>
        {
            var entity = await db.Definitions.FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
            if (entity is null) return Result.Failure<DefinitionDto>(NotFound());
            if (entity.Status != DefinitionStatus.PendingApproval) return Result.Failure<DefinitionDto>(Error.Conflict("WFL.DEF_STATE", "只有待審核的版本可以核准。"));
            if (string.Equals(entity.SubmittedById, actor.UserId, StringComparison.OrdinalIgnoreCase))
                return Result.Failure<DefinitionDto>(Error.Forbidden("WFL.DEF_SELF_APPROVAL", "職責分離：不可核准自己送審的版本。"));

            var validation = ValidateJson(entity.DefinitionJson);
            if (!validation.IsValid) return Result.Failure<DefinitionDto>(Error.Validation("WFL.DEF_INVALID", string.Join("；", validation.Errors)));

            var now = clock.GetUtcNow();
            var previous = await db.Definitions.Where(d => d.DefinitionKey == entity.DefinitionKey && d.Status == DefinitionStatus.Published).ToListAsync(ct).ConfigureAwait(false);
            foreach (var p in previous) p.Status = DefinitionStatus.Archived;
            // 先封存舊版再發佈新版，避免觸發「每鍵唯一發佈版」篩選唯一索引
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            entity.Status = DefinitionStatus.Published;
            entity.ReviewedById = actor.UserId;
            entity.ReviewedBy = actor.Name;
            entity.ReviewedAtUtc = now;
            entity.ReviewComment = WorkflowRuntime.Truncate(request.Comment?.Trim(), 500);
            entity.PublishedAtUtc = now;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            logger.LogInformation("[WFL] 流程定義 {Key} v{Version} 已由 {Reviewer} 核准發佈。", entity.DefinitionKey, entity.Version, actor.UserId);
            return Result.Success(ToDto(entity));
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<DefinitionDto>> RejectAsync(Guid id, ReviewRequest request, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        if (string.IsNullOrWhiteSpace(request.Comment)) return Result.Failure<DefinitionDto>(Error.Validation("WFL.COMMENT_REQUIRED", "駁回時必須填寫理由。"));

        var entity = await db.Definitions.FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (entity is null) return Result.Failure<DefinitionDto>(NotFound());
        if (entity.Status != DefinitionStatus.PendingApproval) return Result.Failure<DefinitionDto>(Error.Conflict("WFL.DEF_STATE", "只有待審核的版本可以駁回。"));
        if (string.Equals(entity.SubmittedById, actor.UserId, StringComparison.OrdinalIgnoreCase))
            return Result.Failure<DefinitionDto>(Error.Forbidden("WFL.DEF_SELF_APPROVAL", "職責分離：不可審核自己送審的版本。"));

        entity.Status = DefinitionStatus.Rejected;
        entity.ReviewedById = actor.UserId;
        entity.ReviewedBy = actor.Name;
        entity.ReviewedAtUtc = clock.GetUtcNow();
        entity.ReviewComment = WorkflowRuntime.Truncate(request.Comment.Trim(), 500);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ToDto(entity);
    }

    /// <summary>刪除未發佈的版本（草稿 / 已駁回）</summary>
    public async Task<Result<bool>> DeleteAsync(Guid id, CancellationToken ct)
    {
        var entity = await db.Definitions.FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (entity is null) return Result.Failure<bool>(NotFound());
        if (entity.Status is not (DefinitionStatus.Draft or DefinitionStatus.Rejected))
            return Result.Failure<bool>(Error.Conflict("WFL.DEF_STATE", "只有草稿或已駁回的版本可以刪除。"));
        if (await db.Processes.AnyAsync(p => p.DefinitionId == id, ct).ConfigureAwait(false))
            return Result.Failure<bool>(Error.Conflict("WFL.DEF_IN_USE", "此版本已有流程實例，不可刪除。"));

        db.Definitions.Remove(entity);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return Result.Success(true);
    }

    /// <summary>種子：定義鍵不存在時直接建立已發佈的第 1 版（系統內建，不經 Maker-Checker）</summary>
    public async Task<bool> SeedPublishedAsync(string key, string name, string? module, string description, WorkflowModel model, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (await db.Definitions.AnyAsync(d => d.DefinitionKey == key, ct).ConfigureAwait(false)) return false;
        var now = clock.GetUtcNow();
        db.Definitions.Add(new WorkflowDefinition
        {
            Id = Guid.NewGuid(),
            DefinitionKey = key,
            Version = 1,
            Name = name,
            Description = description,
            BusinessModule = module,
            Status = DefinitionStatus.Published,
            DefinitionJson = model.ToJson(),
            ChangeNote = "系統內建預設流程",
            CreatedBy = "system",
            CreatedAtUtc = now,
            ReviewedBy = "system",
            ReviewedAtUtc = now,
            PublishedAtUtc = now
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    private static Error? CheckFields(SaveDefinitionRequest r)
    {
        if (!WorkflowDefinitionValidator.IsValidDefinitionKey(r.DefinitionKey?.Trim()))
            return Error.Validation("definitionKey", "定義鍵格式不正確（小寫英數，以句點分段，例如 dfm.version.approval）。");
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 200) return Error.Validation("name", "名稱不可空白且不可超過 200 字。");
        if (r.Description is { Length: > 1000 }) return Error.Validation("description", "說明不可超過 1000 字。");
        if (r.BusinessModule is { Length: > WflFieldLimits.Module }) return Error.Validation("businessModule", "模組代碼過長。");
        if (r.ChangeNote is { Length: > 500 }) return Error.Validation("changeNote", "變更說明不可超過 500 字。");
        if (string.IsNullOrWhiteSpace(r.DefinitionJson) || r.DefinitionJson.Length > 512 * 1024) return Error.Validation("definitionJson", "流程定義不可空白且不可超過 512KB。");
        // 草稿允許不完整，但必須是可解析的 JSON 結構
        return WorkflowModel.TryParse(r.DefinitionJson, out var parseError) is null ? Error.Validation("definitionJson", parseError ?? "流程定義無法解析。") : null;
    }

    private static void Apply(WorkflowDefinition entity, SaveDefinitionRequest r)
    {
        entity.Name = r.Name.Trim();
        entity.Description = string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim();
        entity.BusinessModule = string.IsNullOrWhiteSpace(r.BusinessModule) ? null : r.BusinessModule.Trim().ToUpperInvariant();
        entity.ChangeNote = string.IsNullOrWhiteSpace(r.ChangeNote) ? null : r.ChangeNote.Trim();
        // 以模型重新序列化，正規化格式並丟棄未知欄位
        entity.DefinitionJson = (WorkflowModel.TryParse(r.DefinitionJson, out _) ?? new WorkflowModel()).ToJson();
    }

    private static Error NotFound() => Error.NotFound("WFL.DEF_NOT_FOUND", "找不到流程定義。");

    public static DefinitionDto ToDto(WorkflowDefinition d) => new(
        d.Id, d.DefinitionKey, d.Version, d.Name, d.Description, d.BusinessModule, d.Status, d.DefinitionJson, d.ChangeNote,
        d.SubmittedBy, d.SubmittedById, d.SubmittedAtUtc, d.ReviewedBy, d.ReviewedAtUtc, d.ReviewComment, d.PublishedAtUtc,
        d.CreatedBy, d.CreatedAtUtc, d.RowVersion);
}
