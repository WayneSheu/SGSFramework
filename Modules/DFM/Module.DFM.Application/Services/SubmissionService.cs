using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SGS.Modules.DFM.Application.Abstractions;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Rules;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.FileManagement;
using SGSFramework.Core.Results;
using SGSFramework.DynamicForms;
using SGSFramework.DynamicForms.Engine;
using SGSFramework.DynamicForms.Logic;
using SGSFramework.DynamicForms.Schema;

namespace SGS.Modules.DFM.Application.Services;

/// <summary>
/// 表單填寫：開新表單、存草稿、送出、作廢、查詢與異動軌跡。
/// 送出管線（伺服器為準）：白名單正規化 → 重算公式 → 狀態評估 → 清除隱藏欄位 → 同步驗證
/// → 非同步函式驗證 → 資料來源選項檢查與 *_label 快照 → 產生單號 → 寫入紀錄 / 軌跡 / 查詢索引（同一交易）。
/// </summary>
public sealed class SubmissionService(
    DFMDbContext db,
    DfmSchemaCache schemas,
    DataSourceService dataSources,
    DfmFileService files,
    IOptions<DfmOptions> options,
    IServiceScopeFactory scopes,
    TimeProvider clock,
    IDfmAuditor auditor)
{
    private const int MaxSequenceRetries = 5;

    // ===================== 開新表單 =====================

    public async Task<Result<NewSubmissionDto>> NewAsync(Guid formId, DfmActor actor, CancellationToken ct)
    {
        var def = await db.FormDefinitions.AsNoTracking().FirstOrDefaultAsync(f => f.Id == formId, ct).ConfigureAwait(false);
        var check = CheckFillable(def, actor);
        if (check is not null) return Result.Failure<NewSubmissionDto>(check);

        var schema = await schemas.GetAsync(db, def!.PublishedVersionId!.Value, ct).ConfigureAwait(false);
        if (schema is null) return Result.Failure<NewSubmissionDto>(DfmErrors.VersionNotFound);

        return Result.Success(new NewSubmissionDto(def.Id, def.Code, def.Name, def.PublishedVersionId.Value,
            def.PublishedVersionNumber ?? 0, schema, FormEngine.CreateInitialData(schema, clock)));
    }

    // ===================== 選項（限定表單宣告） =====================

    /// <summary>
    /// 填寫時取得下拉選項：只允許「該表單版本 Schema 宣告過」的資料來源，且採用 Schema 宣告的參數
    /// （呼叫端不可任意指定清單代碼讀取其他清單）；亦套用表單的啟用 / 角色限制。
    /// </summary>
    public async Task<Result<IReadOnlyList<FieldOption>>> OptionsForFormAsync(string code, DataSourceOptionsRequest request, DfmActor actor, CancellationToken ct)
    {
        var fail = (Error e) => Result.Failure<IReadOnlyList<FieldOption>>(e);
        if (request.FormVersionId is not { } versionId) return fail(DfmErrors.Validation("缺少表單版本。"));

        var ctx = await LoadContextAsync(versionId, isNew: false, actor, ct).ConfigureAwait(false);
        if (ctx.Error is not null) return fail(ctx.Error);

        var declared = ctx.Schema!.AllFields()
            .SelectMany(f => f.Component == FieldComponent.Repeater ? (f.Columns ?? []).AsEnumerable<FormFieldBase>() : [f])
            .Select(f => f.DataSource)
            .Where(d => d is not null && string.Equals(d.Code, code, StringComparison.Ordinal))
            .FirstOrDefault(d => SameParameters(d!.Parameters, request.Parameters));
        if (declared is null) return fail(DfmErrors.Validation("此表單未使用該資料來源。", "DFM.DATASOURCE_NOT_DECLARED"));

        return await dataSources.GetOptionsAsync(code, request with { Parameters = declared.Parameters }, actor, ct).ConfigureAwait(false);
    }

    private static bool SameParameters(Dictionary<string, string>? declared, Dictionary<string, string>? requested)
    {
        declared ??= [];
        requested ??= [];
        return declared.Count == requested.Count && declared.All(kv => requested.TryGetValue(kv.Key, out var v) && string.Equals(v, kv.Value, StringComparison.Ordinal));
    }

    // ===================== 預檢 =====================

    /// <summary>送出前預檢（不寫入）：執行完整伺服器驗證，含非同步函式與資料來源檢查。</summary>
    public async Task<Result<PrecheckResultDto>> PrecheckAsync(SaveSubmissionRequest request, Guid? submissionId, DfmActor actor, CancellationToken ct)
    {
        var ctx = await LoadContextAsync(request.FormVersionId, isNew: submissionId is null, actor, ct).ConfigureAwait(false);
        if (ctx.Error is not null) return Result.Failure<PrecheckResultDto>(ctx.Error);

        var previous = await LoadPreviousDataAsync(submissionId, actor, ct).ConfigureAwait(false);
        var processed = await ProcessAsync(ctx.Definition!, ctx.Schema!, request.Data, submissionId, actor, validate: true, previous, ct).ConfigureAwait(false);
        var fileCheck = await CheckFilesAsync(ctx.Schema!, processed.Data, submissionId, actor, ct).ConfigureAwait(false);
        if (fileCheck.IsFailure) return Result.Failure<PrecheckResultDto>(fileCheck.Error);
        Merge(processed.Errors, fileCheck.Value.Errors);
        return Result.Success(new PrecheckResultDto(processed.Data, processed.Errors));
    }

    // ===================== 存草稿 / 送出 =====================

    public Task<Result<SubmissionDto>> CreateAsync(SaveSubmissionRequest request, bool submit, DfmActor actor, CancellationToken ct) =>
        SaveAsync(null, request, submit, actor, ct);

    public Task<Result<SubmissionDto>> UpdateAsync(Guid id, SaveSubmissionRequest request, bool submit, DfmActor actor, CancellationToken ct) =>
        SaveAsync(id, request, submit, actor, ct);

    private async Task<Result<SubmissionDto>> SaveAsync(Guid? id, SaveSubmissionRequest request, bool submit, DfmActor actor, CancellationToken ct)
    {
        if (request.Data is null) return Result.Failure<SubmissionDto>(DfmErrors.Validation("缺少表單資料。"));
        if (Encoding.UTF8.GetByteCount(request.Data.ToJsonString()) > options.Value.MaxDataBytes)
            return Result.Failure<SubmissionDto>(DfmErrors.Validation("表單資料過大。"));

        FormSubmission? entity = null;
        JsonObject? before = null;
        if (id is { } existingId)
        {
            entity = await db.Submissions.FirstOrDefaultAsync(s => s.Id == existingId, ct).ConfigureAwait(false);
            if (entity is null) return Result.Failure<SubmissionDto>(DfmErrors.SubmissionNotFound);
            if (!IsOwner(entity, actor)) return Result.Failure<SubmissionDto>(DfmErrors.Forbidden("只能修改自己的草稿。"));
            if (entity.Status != SubmissionStatus.Draft)
                return Result.Failure<SubmissionDto>(Error.Conflict("DFM.SUBMISSION_STATE", "已送出或作廢的紀錄不可修改。"));
            if (!string.IsNullOrEmpty(request.RowVersion) && !RowVersionMatches(entity.RowVersion, request.RowVersion))
                return Result.Failure<SubmissionDto>(DfmErrors.Concurrency);
            if (entity.FormVersionId != request.FormVersionId)
                return Result.Failure<SubmissionDto>(DfmErrors.Validation("草稿的表單版本不可變更。"));
            before = JsonNode.Parse(entity.DataJson) as JsonObject;
        }

        var ctx = await LoadContextAsync(request.FormVersionId, isNew: entity is null, actor, ct).ConfigureAwait(false);
        if (ctx.Error is not null) return Result.Failure<SubmissionDto>(ctx.Error);
        var def = ctx.Definition!;
        var schema = ctx.Schema!;

        var processed = await ProcessAsync(def, schema, request.Data, id, actor, validate: submit, before, ct).ConfigureAwait(false);
        if (submit && processed.Errors.Count > 0) return Result.Failure<SubmissionDto>(DfmErrors.Fields(processed.Errors));

        // 檔案歸屬檢查草稿也要做：不可引用他人的檔案或其他紀錄的檔案
        var fileCheck = await CheckFilesAsync(schema, processed.Data, id, actor, ct).ConfigureAwait(false);
        if (fileCheck.IsFailure) return Result.Failure<SubmissionDto>(fileCheck.Error);
        if (fileCheck.Value.Errors.Count > 0) return Result.Failure<SubmissionDto>(DfmErrors.Fields(fileCheck.Value.Errors));

        var now = clock.GetUtcNow();
        var isNew = entity is null;
        if (entity is null && !submit)
        {
            var drafts = await db.Submissions.CountAsync(s => s.OwnerId == actor.UserId && s.FormDefinitionId == def.Id && s.Status == SubmissionStatus.Draft, ct).ConfigureAwait(false);
            if (drafts >= options.Value.MaxDraftsPerForm)
                return Result.Failure<SubmissionDto>(Error.Conflict("DFM.DRAFT_LIMIT", $"此表單的草稿已達上限（{options.Value.MaxDraftsPerForm} 份），請先送出或刪除舊草稿。"));
        }
        if (entity is null)
        {
            entity = new FormSubmission
            {
                FormDefinitionId = def.Id,
                FormVersionId = request.FormVersionId,
                FormCode = def.Code,
                VersionNumber = ctx.VersionNumber,
                OwnerId = actor.UserId,
                OwnerName = actor.UserName,
                CreatedBy = actor.UserName,
                CreatedAtUtc = now,
            };
            db.Submissions.Add(entity);
        }
        else
        {
            entity.UpdatedBy = actor.UserName;
            entity.UpdatedAtUtc = now;
        }

        var dataJson = processed.Data.ToJsonString(DynamicFormJson.Options);
        entity.DataJson = dataJson;

        if (submit)
        {
            entity.Status = SubmissionStatus.Submitted;
            entity.SubmittedAtUtc = now;
            entity.DocumentNo = await NextDocumentNoAsync(def, now, ct).ConfigureAwait(false);
            WriteIndex(entity, def.Id, schema, processed.Data);
        }

        // 草稿續存但內容完全沒變：不新增歷程列（避免反覆儲存放大資料量）；建立與送出一律留下軌跡
        var changed = DfmRules.ChangedFields(before, processed.Data).ToList();
        if (submit || isNew || changed.Count > 0)
        {
            db.SubmissionHistory.Add(new FormSubmissionHistory
            {
                SubmissionId = entity.Id,
                Action = submit ? "Submit" : isNew ? "Create" : "SaveDraft",
                Actor = actor.UserName,
                AtUtc = now,
                BeforeJson = before?.ToJsonString(DynamicFormJson.Options),
                AfterJson = dataJson,
                ChangedFields = Truncate(string.Join(",", changed), 2000),
                Note = submit ? entity.DocumentNo : null,
            });
        }

        var removedFiles = await files.SyncLinksAsync(entity.Id, fileCheck.Value.Refs, fileCheck.Value.Metadata, ct).ConfigureAwait(false);

        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure<SubmissionDto>(DfmErrors.Concurrency);
        }
        catch (DbUpdateException)
        {
            // FileId 唯一索引：並行時同一檔案被兩筆紀錄引用
            return Result.Failure<SubmissionDto>(Error.Conflict("DFM.FILE_CONFLICT", "附件已被其他紀錄引用，請重新上傳後再試。"));
        }

        await files.DeleteQuietlyAsync(removedFiles).ConfigureAwait(false);
        return Result.Success(ToDto(entity, def.Name, schema, processed.Data, actor));
    }

    // ===================== 作廢 / 刪除草稿 =====================

    public async Task<Result<SubmissionDto>> VoidAsync(Guid id, VoidSubmissionRequest request, DfmActor actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Reason)) return Result.Failure<SubmissionDto>(DfmErrors.Validation("作廢須填寫理由。"));
        if (!actor.CanVoidSubmissions) return Result.Failure<SubmissionDto>(DfmErrors.Forbidden("沒有作廢權限。"));

        var entity = await db.Submissions.FirstOrDefaultAsync(s => s.Id == id, ct).ConfigureAwait(false);
        // 與讀取一致：看不到的紀錄不可作廢，且不洩漏是否存在
        if (entity is null || (!IsOwner(entity, actor) && !actor.CanReadAllSubmissions))
            return Result.Failure<SubmissionDto>(DfmErrors.SubmissionNotFound);
        if (!string.IsNullOrEmpty(request.RowVersion) && !RowVersionMatches(entity.RowVersion, request.RowVersion))
            return Result.Failure<SubmissionDto>(DfmErrors.Concurrency);
        if (entity.Status != SubmissionStatus.Submitted)
            return Result.Failure<SubmissionDto>(Error.Conflict("DFM.SUBMISSION_STATE", "只有已送出的紀錄可以作廢。"));

        var now = clock.GetUtcNow();
        entity.Status = SubmissionStatus.Voided;
        entity.VoidReason = request.Reason.Trim();
        entity.VoidedBy = actor.UserName;
        entity.VoidedAtUtc = now;
        entity.UpdatedBy = actor.UserName;
        entity.UpdatedAtUtc = now;
        db.SubmissionHistory.Add(new FormSubmissionHistory
        {
            SubmissionId = entity.Id, Action = "Void", Actor = actor.UserName, AtUtc = now, Note = Truncate(entity.VoidReason, 500),
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        auditor.Record(DfmAuditActions.SubmissionVoid, true, actor, "作廢填寫紀錄 {DocumentNo}（{SubmissionId}）", entity.DocumentNo, entity.Id);

        return await GetAsync(id, actor, ct).ConfigureAwait(false);
    }

    public async Task<Result<bool>> DeleteDraftAsync(Guid id, DfmActor actor, CancellationToken ct)
    {
        var entity = await db.Submissions.FirstOrDefaultAsync(s => s.Id == id, ct).ConfigureAwait(false);
        if (entity is null) return Result.Failure<bool>(DfmErrors.SubmissionNotFound);
        if (!IsOwner(entity, actor)) return Result.Failure<bool>(DfmErrors.Forbidden("只能刪除自己的草稿。"));
        if (entity.Status != SubmissionStatus.Draft)
            return Result.Failure<bool>(Error.Conflict("DFM.SUBMISSION_STATE", "已送出的紀錄不可刪除，請改用作廢。"));
        var fileIds = await db.SubmissionFiles.Where(f => f.SubmissionId == id).Select(f => f.FileId).ToListAsync(ct).ConfigureAwait(false);
        db.Submissions.Remove(entity); // 連結列以 FK cascade 刪除
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await files.DeleteQuietlyAsync(fileIds).ConfigureAwait(false);
        return Result.Success(true);
    }

    // ===================== 查詢 =====================

    public async Task<Result<SubmissionDto>> GetAsync(Guid id, DfmActor actor, CancellationToken ct)
    {
        var entity = await db.Submissions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct).ConfigureAwait(false);
        if (entity is null) return Result.Failure<SubmissionDto>(DfmErrors.SubmissionNotFound);
        if (!IsOwner(entity, actor) && !actor.CanReadAllSubmissions)
            return Result.Failure<SubmissionDto>(DfmErrors.SubmissionNotFound); // 不洩漏他人紀錄是否存在

        var schema = await schemas.GetAsync(db, entity.FormVersionId, ct).ConfigureAwait(false);
        if (schema is null) return Result.Failure<SubmissionDto>(DfmErrors.VersionNotFound);
        var name = await db.FormDefinitions.AsNoTracking().Where(f => f.Id == entity.FormDefinitionId)
            .Select(f => f.Name).FirstAsync(ct).ConfigureAwait(false);
        var data = JsonNode.Parse(entity.DataJson) as JsonObject ?? [];
        var fileList = (await files.LinksAsync(entity.Id, ct).ConfigureAwait(false)).Values
            .Select(f => new DfmUploadedFileDto(f.FileId, f.FileName, f.FileSize, f.ContentType)).ToList();
        return Result.Success(ToDto(entity, name, schema, data, actor) with { Files = fileList });
    }

    public async Task<DfmPage<SubmissionListItemDto>> SearchAsync(SubmissionSearchRequest request, DfmActor actor, CancellationToken ct)
    {
        var q = BuildQuery(request, actor);
        var (page, size) = FormCatalogService.Paging(request.Page, request.PageSize);
        var total = await q.CountAsync(ct).ConfigureAwait(false);
        var rows = await (from s in q
                          join f in db.FormDefinitions.AsNoTracking() on s.FormDefinitionId equals f.Id
                          orderby s.SubmittedAtUtc ?? s.CreatedAtUtc descending
                          select new SubmissionListItemDto(s.Id, s.FormDefinitionId, s.FormCode, f.Name, s.VersionNumber, s.DocumentNo,
                              s.Status, s.OwnerName, s.SubmittedAtUtc, s.CreatedAtUtc, s.UpdatedAtUtc))
            .Skip((page - 1) * size).Take(size).ToListAsync(ct).ConfigureAwait(false);
        return new DfmPage<SubmissionListItemDto>(rows, total, page, size);
    }

    /// <summary>填寫紀錄查詢條件（權限過濾：未具 READ_ALL 只看自己的紀錄）。</summary>
    private IQueryable<FormSubmission> BuildQuery(SubmissionSearchRequest request, DfmActor actor)
    {
        var q = db.Submissions.AsNoTracking().AsQueryable();
        if (request.MineOnly || !actor.CanReadAllSubmissions) q = q.Where(s => s.OwnerId == actor.UserId);
        if (request.FormDefinitionId is { } formId) q = q.Where(s => s.FormDefinitionId == formId);
        if (request.Status is { } status) q = q.Where(s => s.Status == status);
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var k = request.Keyword.Trim();
            q = q.Where(s => (s.DocumentNo != null && s.DocumentNo.Contains(k)) || s.OwnerName.Contains(k));
        }
        if (request.SubmittedFrom is { } from) q = q.Where(s => s.SubmittedAtUtc >= from);
        if (request.SubmittedTo is { } to) q = q.Where(s => s.SubmittedAtUtc <= to);

        foreach (var filter in request.Filters.Where(f => !string.IsNullOrWhiteSpace(f.FieldKey)).Take(10))
        {
            var key = filter.FieldKey;
            var value = filter.Value ?? string.Empty;
            var number = decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : (decimal?)null;
            var date = DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateTime?)null;
            var index = db.SubmissionIndex.AsNoTracking().Where(i => i.FieldKey == key);
            index = filter.Operator?.ToLowerInvariant() switch
            {
                "contains" => index.Where(i => i.StringValue != null && i.StringValue.Contains(value)),
                "gte" when number is not null => index.Where(i => i.NumberValue >= number),
                "lte" when number is not null => index.Where(i => i.NumberValue <= number),
                "gte" when date is not null => index.Where(i => i.DateValue >= date),
                "lte" when date is not null => index.Where(i => i.DateValue <= date),
                _ when number is not null => index.Where(i => i.NumberValue == number || i.StringValue == value),
                _ => index.Where(i => i.StringValue == value),
            };
            q = q.Where(s => index.Any(i => i.SubmissionId == s.Id));
        }

        return q;
    }

    public async Task<Result<IReadOnlyList<SubmissionHistoryDto>>> HistoryAsync(Guid id, DfmActor actor, CancellationToken ct)
    {
        var entity = await db.Submissions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct).ConfigureAwait(false);
        if (entity is null || (!IsOwner(entity, actor) && !actor.CanReadAllSubmissions))
            return Result.Failure<IReadOnlyList<SubmissionHistoryDto>>(DfmErrors.SubmissionNotFound);
        var rows = await db.SubmissionHistory.AsNoTracking().Where(h => h.SubmissionId == id).OrderBy(h => h.AtUtc).ThenBy(h => h.Id)
            .Select(h => new SubmissionHistoryDto(h.Id, h.Action, h.Actor, h.AtUtc, h.ChangedFields, h.Note))
            .ToListAsync(ct).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<SubmissionHistoryDto>>(rows);
    }

    /// <summary>匯出用：取出某張表單已送出的紀錄與其各自的 Schema（依權限過濾）。</summary>
    public async Task<Result<(FormDefinition Definition, IReadOnlyList<(FormSubmission Submission, FormSchema Schema, JsonObject Data)> Rows)>> LoadForExportAsync(
        Guid formId, SubmissionSearchRequest request, DfmActor actor, int maxRows, CancellationToken ct)
    {
        var def = await db.FormDefinitions.AsNoTracking().FirstOrDefaultAsync(f => f.Id == formId, ct).ConfigureAwait(false);
        if (def is null) return Result.Failure<(FormDefinition, IReadOnlyList<(FormSubmission, FormSchema, JsonObject)>)>(DfmErrors.FormNotFound);

        // 匯出不含草稿（他人的半成品資料不應被帶出），並限制筆數與資料量
        var limited = BuildQuery(request with { FormDefinitionId = formId }, actor)
            .Where(x => x.Status != SubmissionStatus.Draft)
            .OrderByDescending(x => x.SubmittedAtUtc ?? x.CreatedAtUtc)
            .Take(Math.Clamp(maxRows, 1, 20_000));
        var chars = await limited.Select(x => (long)x.DataJson.Length).SumAsync(ct).ConfigureAwait(false);
        if (chars > options.Value.MaxExportDataChars)
            return Result.Failure<(FormDefinition, IReadOnlyList<(FormSubmission, FormSchema, JsonObject)>)>(
                DfmErrors.Validation("符合條件的資料量過大，請縮小查詢範圍（日期、狀態或關鍵字）後再匯出。"));
        var entities = await limited.ToListAsync(ct).ConfigureAwait(false);
        var rows = new List<(FormSubmission, FormSchema, JsonObject)>();
        foreach (var s in entities.OrderBy(e => e.SubmittedAtUtc ?? e.CreatedAtUtc))
        {
            var schema = await schemas.GetAsync(db, s.FormVersionId, ct).ConfigureAwait(false);
            if (schema is null) continue;
            rows.Add((s, schema, JsonNode.Parse(s.DataJson) as JsonObject ?? []));
        }
        return Result.Success<(FormDefinition, IReadOnlyList<(FormSubmission, FormSchema, JsonObject)>)>((def, rows));
    }

    // ===================== 內部 =====================

    private sealed record LoadedContext(FormDefinition? Definition, FormSchema? Schema, int VersionNumber, Error? Error);

    private async Task<LoadedContext> LoadContextAsync(Guid versionId, bool isNew, DfmActor actor, CancellationToken ct)
    {
        var version = await db.FormVersions.AsNoTracking()
            .Where(v => v.Id == versionId)
            .Select(v => new { v.FormDefinitionId, v.VersionNumber, v.Status })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (version is null || version.Status is not (FormVersionStatus.Published or FormVersionStatus.Archived))
            return new(null, null, 0, DfmErrors.VersionNotFound);

        var def = await db.FormDefinitions.AsNoTracking().FirstOrDefaultAsync(f => f.Id == version.FormDefinitionId, ct).ConfigureAwait(false);
        var check = CheckFillable(def, actor);
        if (check is not null) return new(null, null, 0, check);

        // 新建一律須用目前發佈版：舊版（Archived）只供「既有草稿」續填，避免繞過新版的驗證規則與審核成果
        if (isNew && def!.PublishedVersionId != versionId)
            return new(null, null, 0, Error.Conflict("DFM.VERSION_SUPERSEDED", "表單已有新版本，請重新開啟表單後再填寫。"));

        var schema = await schemas.GetAsync(db, versionId, ct).ConfigureAwait(false);
        return schema is null ? new(null, null, 0, DfmErrors.VersionNotFound) : new(def, schema, version.VersionNumber, null);
    }

    private sealed record FileCheck(List<DfmFileRef> Refs, Dictionary<Guid, FileMetadataDto> Metadata, Dictionary<string, List<string>> Errors);

    private async Task<Result<FileCheck>> CheckFilesAsync(FormSchema schema, JsonObject data, Guid? submissionId, DfmActor actor, CancellationToken ct)
    {
        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var refs = DfmFileService.CollectRefs(schema, data, errors);
        var metadata = new Dictionary<Guid, FileMetadataDto>();
        var validated = await files.ValidateAsync(submissionId, refs, actor, metadata, ct).ConfigureAwait(false);
        if (validated.IsFailure) return Result.Failure<FileCheck>(validated.Error);
        Merge(errors, validated.Value);
        return Result.Success(new FileCheck(refs, metadata, errors));
    }

    private static void Merge(Dictionary<string, List<string>> target, Dictionary<string, List<string>> source)
    {
        foreach (var (key, messages) in source)
        {
            if (!target.TryGetValue(key, out var list)) target[key] = list = [];
            list.AddRange(messages.Where(m => !list.Contains(m)));
        }
    }

    private static Error? CheckFillable(FormDefinition? def, DfmActor actor)
    {
        if (def is null) return DfmErrors.FormNotFound;
        if (!def.IsEnabled) return Error.Conflict("DFM.FORM_DISABLED", "表單已停用。");
        if (def.PublishedVersionId is null) return Error.Conflict("DFM.FORM_UNPUBLISHED", "表單尚未發佈。");
        if (!DfmRules.IsRoleAllowed(def.AllowedRoles, actor.Roles)) return DfmErrors.Forbidden("您的角色不可填寫此表單。");
        return null;
    }

    /// <summary>取得自己草稿已儲存的資料（供「唯讀的 @today／@now 欄位」沿用原值）；非自己的或不存在者回傳 null。</summary>
    private async Task<JsonObject?> LoadPreviousDataAsync(Guid? submissionId, DfmActor actor, CancellationToken ct)
    {
        if (submissionId is not { } sid) return null;
        var json = await db.Submissions.AsNoTracking()
            .Where(s => s.Id == sid && s.OwnerId == actor.UserId && s.Status == SubmissionStatus.Draft)
            .Select(s => s.DataJson)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return json is null ? null : JsonNode.Parse(json) as JsonObject;
    }

    private async Task<FormProcessResult> ProcessAsync(FormDefinition def, FormSchema schema, JsonObject raw, Guid? submissionId,
        DfmActor actor, bool validate, JsonObject? previous, CancellationToken ct)
    {
        // 先做一次不含 async 的處理取得正規化資料，再以其執行非同步函式
        var first = FormEngine.Process(schema, (JsonObject)raw.DeepClone(), asyncResults: null, validate: false, previous: previous, clock: clock);
        JsonObject? asyncResults = null;
        if (validate && schema.ValidationRules.Any(r => r.AsyncFunctions.Count > 0))
        {
            asyncResults = await dataSources.RunAsyncFunctionsAsync(schema,
                new AsyncFormFunctionContext(def.Id, def.Code, submissionId, first.Data, actor), ct).ConfigureAwait(false);
        }

        var result = validate ? FormEngine.Process(schema, (JsonObject)raw.DeepClone(), asyncResults ?? [], validate: true, previous: previous, clock: clock) : first;
        FormEngine.ApplyStaticLabels(schema, result.Data);
        await dataSources.ApplyDataSourceAsync(schema, result.Data, result.State, actor, validate ? result.Errors : null, ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// 取得下一個單號：在獨立 scope 的 DbContext 以 LastValue 作為並行權杖遞增並立即提交，衝突時重試
    /// （SQL Server 與測試用 InMemory 皆適用）。取號與送出不在同一交易，送出失敗時會留下跳號，屬可接受的設計。
    /// </summary>
    private async Task<string> NextDocumentNoAsync(FormDefinition def, DateTimeOffset now, CancellationToken ct)
    {
        var period = DfmRules.PeriodKey(def.DocNoDateFormat, now);
        for (int attempt = 0; ; attempt++)
        {
            await using var scope = scopes.CreateAsyncScope();
            var seqDb = scope.ServiceProvider.GetRequiredService<DFMDbContext>();
            var row = await seqDb.DocumentSequences.FirstOrDefaultAsync(s => s.FormDefinitionId == def.Id && s.Period == period, ct).ConfigureAwait(false);
            if (row is null)
            {
                row = new FormDocumentSequence { FormDefinitionId = def.Id, Period = period, LastValue = 1 };
                seqDb.DocumentSequences.Add(row);
            }
            else
            {
                row.LastValue += 1;
            }
            try
            {
                await seqDb.SaveChangesAsync(ct).ConfigureAwait(false);
                return DfmRules.FormatDocumentNo(def.DocNoPrefix, def.DocNoDateFormat, def.DocNoSeqDigits, now, row.LastValue);
            }
            catch (DbUpdateException) when (attempt < MaxSequenceRetries)
            {
                // 並行取號衝突（同時插入首筆或 LastValue 已被他人遞增）：重試
            }
        }
    }

    private void WriteIndex(FormSubmission entity, Guid formId, FormSchema schema, JsonObject data)
    {
        foreach (var field in schema.AllFields().Where(f => f.Indexed))
        {
            var value = data[field.Key];
            if (JsonLogic.IsBlank(value)) continue;
            // 注意：不可寫成 `arr : [value]`，三元運算會把集合運算式推成 JsonArray 而觸發「節點已有父節點」
            IEnumerable<JsonNode?> values = value is JsonArray arr ? arr : new JsonNode?[] { value };
            foreach (var v in values.Take(50))
            {
                var index = new FormSubmissionIndex { SubmissionId = entity.Id, FormDefinitionId = formId, FieldKey = field.Key };
                switch (field.Component)
                {
                    case FieldComponent.Number:
                    case FieldComponent.Formula:
                        index.NumberValue = JsonLogic.ToNumber(v);
                        index.StringValue = Truncate(JsonLogic.ToText(v), 400);
                        break;
                    case FieldComponent.Date:
                    case FieldComponent.DateTime:
                        index.DateValue = DateTime.TryParse(JsonLogic.ToText(v), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
                        index.StringValue = Truncate(JsonLogic.ToText(v), 400);
                        break;
                    default:
                        index.StringValue = Truncate(JsonLogic.ToText(v), 400);
                        break;
                }
                db.SubmissionIndex.Add(index);
            }
        }
    }

    private static bool IsOwner(FormSubmission s, DfmActor actor) => string.Equals(s.OwnerId, actor.UserId, StringComparison.Ordinal);

    private static bool RowVersionMatches(byte[] current, string provided)
    {
        try { return current.AsSpan().SequenceEqual(Convert.FromBase64String(provided)); }
        catch (FormatException) { return false; }
    }

    private static string? Truncate(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    private static SubmissionDto ToDto(FormSubmission s, string formName, FormSchema schema, JsonObject data, DfmActor actor) => new(
        s.Id, s.FormDefinitionId, s.FormCode, formName, s.FormVersionId, s.VersionNumber, s.DocumentNo, s.Status,
        s.OwnerId, s.OwnerName, s.SubmittedAtUtc, s.VoidReason, s.VoidedBy, s.VoidedAtUtc, s.CreatedAtUtc, s.UpdatedAtUtc,
        Convert.ToBase64String(s.RowVersion ?? []),
        s.Status == SubmissionStatus.Draft && IsOwner(s, actor),
        schema, data);
}
