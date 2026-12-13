using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Rules;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Governance;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;
using SGSFramework.Core.Workflows;
using SGSFramework.DynamicForms;
using SGSFramework.DynamicForms.Builder;
using SGSFramework.DynamicForms.Schema;

namespace SGS.Modules.DFM.Application.Services;

/// <summary>
/// 表單主檔、版本（設計 → 送審 → 核准發佈，Maker-Checker）與範本維護。
/// 發佈時伺服器以 BuilderJson 重新編譯 Schema，不信任前端送來的編譯結果。
/// </summary>
public sealed class FormCatalogService(
    DFMDbContext db,
    DataSourceService dataSources,
    IOptions<DfmOptions> options,
    TimeProvider clock,
    IServiceProvider services,
    IDfmAuditor auditor)
{
    private DfmOptions Options => options.Value;

    /// <summary>
    /// 版本發佈是否須他人核准：優先採用「系統配置」頁的審批設定（core.SystemSettings，即時生效），
    /// Host 未提供該服務時（例如單元測試）退回 appsettings 的 Dfm:RequireApproval。
    /// </summary>
    private async Task<bool> RequireApprovalAsync(CancellationToken ct) =>
        services.GetService(typeof(IWorkflowGovernanceSettings)) is IWorkflowGovernanceSettings governance
            ? await governance.IsDfmApprovalRequiredAsync(ct).ConfigureAwait(false)
            : Options.RequireApproval;

    /// <summary>工作流程鍵：表單版本發佈核准（由 SGS.Modules.WFL 內建種子建立）</summary>
    public const string WorkflowDefinitionKey = "dfm.version.approval";

    /// <summary>工作流程中的來源模組代碼</summary>
    public const string WorkflowModule = "DFM";

    public static string WorkflowKey(Guid versionId) => versionId.ToString("N");

    /// <summary>
    /// 版本核准是否改走工作流程：系統配置啟用、工作流模組已安裝、且流程已發佈。
    /// 任一條件不成立即回到 DFM 內建 Maker-Checker（向下相容）。
    /// </summary>
    private async Task<IWorkflowLauncher?> WorkflowLauncherAsync(CancellationToken ct)
    {
        if (services.GetService(typeof(IWorkflowGovernanceSettings)) is not IWorkflowGovernanceSettings governance
            || !await governance.IsDfmWorkflowEnabledAsync(ct).ConfigureAwait(false))
            return null;
        if (services.GetService(typeof(IWorkflowLauncher)) is not IWorkflowLauncher launcher || !launcher.IsAvailable) return null;
        return await launcher.HasPublishedDefinitionAsync(WorkflowDefinitionKey, ct).ConfigureAwait(false) ? launcher : null;
    }

    /// <summary>版本目前是否有進行中的工作流程（有則不可在 DFM 直接核准 / 駁回）</summary>
    private async Task<bool> InWorkflowAsync(Guid versionId, CancellationToken ct) =>
        services.GetService(typeof(IWorkflowLauncher)) is IWorkflowLauncher { IsAvailable: true } launcher
        && await launcher.GetStateAsync(WorkflowModule, WorkflowKey(versionId), ct).ConfigureAwait(false) == WorkflowProcessState.Running;

    // ===================== 表單主檔 =====================

    public async Task<DfmPage<FormDefinitionDto>> SearchAsync(FormSearchRequest request, DfmActor actor, CancellationToken ct)
    {
        var q = db.FormDefinitions.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var k = request.Keyword.Trim();
            q = q.Where(f => f.Code.Contains(k) || f.Name.Contains(k));
        }
        if (!string.IsNullOrWhiteSpace(request.CategoryCode)) q = q.Where(f => f.CategoryCode == request.CategoryCode);
        if (request.IsEnabled is { } enabled) q = q.Where(f => f.IsEnabled == enabled);
        if (request.FillableOnly) q = q.Where(f => f.IsEnabled && f.PublishedVersionId != null);

        var (page, size) = Paging(request.Page, request.PageSize);
        List<FormDefinition> rows;
        int total;
        if (request.FillableOnly)
        {
            // 角色限制在記憶體中比對（AllowedRoles 為逗號清單）；可填寫表單數量通常不大
            var all = await q.OrderBy(f => f.CategoryCode).ThenBy(f => f.Name).ToListAsync(ct).ConfigureAwait(false);
            var allowed = all.Where(f => DfmRules.IsRoleAllowed(f.AllowedRoles, actor.Roles)).ToList();
            total = allowed.Count;
            rows = allowed.Skip((page - 1) * size).Take(size).ToList();
        }
        else
        {
            total = await q.CountAsync(ct).ConfigureAwait(false);
            rows = await q.OrderBy(f => f.Code).Skip((page - 1) * size).Take(size).ToListAsync(ct).ConfigureAwait(false);
        }

        var ids = rows.Select(r => r.Id).ToList();
        var open = await db.FormVersions.AsNoTracking()
            .Where(v => ids.Contains(v.FormDefinitionId)
                        && (v.Status == FormVersionStatus.Draft || v.Status == FormVersionStatus.PendingApproval || v.Status == FormVersionStatus.Rejected))
            .Select(v => new { v.FormDefinitionId, v.Id, v.Status })
            .ToListAsync(ct).ConfigureAwait(false);
        var openMap = open.GroupBy(o => o.FormDefinitionId).ToDictionary(g => g.Key, g => g.First());

        return new DfmPage<FormDefinitionDto>(
            rows.Select(r => ToDto(r, openMap.TryGetValue(r.Id, out var o) ? (o.Id, o.Status) : null)).ToList(),
            total, page, size);
    }

    public async Task<Result<FormDefinitionDto>> GetAsync(Guid id, CancellationToken ct)
    {
        var def = await db.FormDefinitions.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct).ConfigureAwait(false);
        if (def is null) return Result.Failure<FormDefinitionDto>(DfmErrors.FormNotFound);
        return Result.Success(ToDto(def, await OpenVersionAsync(id, ct).ConfigureAwait(false)));
    }

    public async Task<Result<FormDefinitionDto>> CreateAsync(CreateFormRequest request, DfmActor actor, CancellationToken ct)
    {
        var code = request.Code?.Trim().ToUpperInvariant() ?? string.Empty;
        if (!DfmRules.IsValidFormCode(code))
            return Result.Failure<FormDefinitionDto>(DfmErrors.Validation("表單代碼需為大寫英文開頭，僅含大寫英數字與底線，2~50 字。"));
        if (string.IsNullOrWhiteSpace(request.Name))
            return Result.Failure<FormDefinitionDto>(DfmErrors.Validation("請填寫表單名稱。"));
        var prefix = string.IsNullOrWhiteSpace(request.DocNoPrefix) ? code[..Math.Min(code.Length, 20)] : request.DocNoPrefix.Trim();
        if (DfmRules.ValidateDocNoRule(prefix, request.DocNoDateFormat, request.DocNoSeqDigits) is { } ruleError)
            return Result.Failure<FormDefinitionDto>(DfmErrors.Validation(ruleError));
        if (await db.FormDefinitions.AnyAsync(f => f.Code == code, ct).ConfigureAwait(false))
            return Result.Failure<FormDefinitionDto>(Error.Conflict("DFM.FORM_CODE_DUPLICATE", $"表單代碼已存在：{code}"));

        FormBuilderModel builder;
        if (request.TemplateId is { } templateId)
        {
            var template = await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == templateId && t.IsEnabled, ct).ConfigureAwait(false);
            if (template is null) return Result.Failure<FormDefinitionDto>(DfmErrors.TemplateNotFound);
            builder = DynamicFormJson.DeserializeBuilder(template.BuilderJson);
        }
        else
        {
            builder = new FormBuilderModel { Steps = [new BuilderStep { Id = "step1", Title = "基本資料" }] };
        }
        builder.FormCode = code;
        if (string.IsNullOrWhiteSpace(builder.Title)) builder.Title = request.Name.Trim();

        var now = clock.GetUtcNow();
        var def = new FormDefinition
        {
            Code = code,
            Name = request.Name.Trim(),
            Description = request.Description?.Trim(),
            CategoryCode = request.CategoryCode?.Trim(),
            AllowedRoles = DfmRules.NormalizeRoles(request.AllowedRoles),
            DocNoPrefix = prefix,
            DocNoDateFormat = string.IsNullOrWhiteSpace(request.DocNoDateFormat) ? null : request.DocNoDateFormat,
            DocNoSeqDigits = request.DocNoSeqDigits,
            LatestVersionNumber = 1,
            CreatedBy = actor.UserName,
            CreatedAtUtc = now,
        };
        db.FormDefinitions.Add(def);
        var version = new FormVersion
        {
            FormDefinitionId = def.Id,
            VersionNumber = 1,
            Status = FormVersionStatus.Draft,
            BuilderJson = DynamicFormJson.Serialize(builder),
            ChangeNote = "初版",
            CreatedBy = actor.UserName,
            CreatedAtUtc = now,
        };
        db.FormVersions.Add(version);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return Result.Success(ToDto(def, (version.Id, version.Status)));
    }

    public async Task<Result<FormDefinitionDto>> UpdateAsync(Guid id, UpdateFormRequest request, DfmActor actor, CancellationToken ct)
    {
        var def = await db.FormDefinitions.FirstOrDefaultAsync(f => f.Id == id, ct).ConfigureAwait(false);
        if (def is null) return Result.Failure<FormDefinitionDto>(DfmErrors.FormNotFound);
        if (string.IsNullOrWhiteSpace(request.Name)) return Result.Failure<FormDefinitionDto>(DfmErrors.Validation("請填寫表單名稱。"));
        if (DfmRules.ValidateDocNoRule(request.DocNoPrefix, request.DocNoDateFormat, request.DocNoSeqDigits) is { } ruleError)
            return Result.Failure<FormDefinitionDto>(DfmErrors.Validation(ruleError));

        def.Name = request.Name.Trim();
        def.Description = request.Description?.Trim();
        def.CategoryCode = request.CategoryCode?.Trim();
        def.AllowedRoles = DfmRules.NormalizeRoles(request.AllowedRoles);
        def.DocNoPrefix = request.DocNoPrefix.Trim();
        def.DocNoDateFormat = string.IsNullOrWhiteSpace(request.DocNoDateFormat) ? null : request.DocNoDateFormat;
        def.DocNoSeqDigits = request.DocNoSeqDigits;
        def.UpdatedBy = actor.UserName;
        def.UpdatedAtUtc = clock.GetUtcNow();
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return Result.Success(ToDto(def, await OpenVersionAsync(id, ct).ConfigureAwait(false)));
    }

    public async Task<Result<FormDefinitionDto>> SetEnabledAsync(Guid id, bool enabled, DfmActor actor, CancellationToken ct)
    {
        var def = await db.FormDefinitions.FirstOrDefaultAsync(f => f.Id == id, ct).ConfigureAwait(false);
        if (def is null) return Result.Failure<FormDefinitionDto>(DfmErrors.FormNotFound);
        def.IsEnabled = enabled;
        def.UpdatedBy = actor.UserName;
        def.UpdatedAtUtc = clock.GetUtcNow();
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        auditor.Record(enabled ? DfmAuditActions.FormEnable : DfmAuditActions.FormDisable, true, actor, "表單 {FormCode}", def.Code);
        return Result.Success(ToDto(def, await OpenVersionAsync(id, ct).ConfigureAwait(false)));
    }

    // ===================== 版本 =====================

    public async Task<IReadOnlyList<FormVersionSummaryDto>> ListVersionsAsync(Guid formId, CancellationToken ct)
    {
        var def = await db.FormDefinitions.AsNoTracking().FirstOrDefaultAsync(f => f.Id == formId, ct).ConfigureAwait(false);
        if (def is null) return [];
        var rows = await db.FormVersions.AsNoTracking().Where(v => v.FormDefinitionId == formId)
            .OrderByDescending(v => v.VersionNumber).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(v => ToSummary(v, def)).ToList();
    }

    public async Task<DfmPage<FormVersionSummaryDto>> SearchVersionsAsync(VersionSearchRequest request, CancellationToken ct)
    {
        var q = from v in db.FormVersions.AsNoTracking()
                join f in db.FormDefinitions.AsNoTracking() on v.FormDefinitionId equals f.Id
                select new { v, f };
        if (request.Status is { } status) q = q.Where(x => x.v.Status == status);
        if (request.FormDefinitionId is { } formId) q = q.Where(x => x.v.FormDefinitionId == formId);

        var (page, size) = Paging(request.Page, request.PageSize);
        var total = await q.CountAsync(ct).ConfigureAwait(false);
        var rows = await q.OrderByDescending(x => x.v.SubmittedAtUtc ?? x.v.CreatedAtUtc)
            .Skip((page - 1) * size).Take(size).ToListAsync(ct).ConfigureAwait(false);
        return new DfmPage<FormVersionSummaryDto>(rows.Select(x => ToSummary(x.v, x.f)).ToList(), total, page, size);
    }

    public async Task<Result<FormVersionDto>> GetVersionAsync(Guid versionId, CancellationToken ct)
    {
        var v = await db.FormVersions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == versionId, ct).ConfigureAwait(false);
        if (v is null) return Result.Failure<FormVersionDto>(DfmErrors.VersionNotFound);
        var def = await db.FormDefinitions.AsNoTracking().FirstAsync(f => f.Id == v.FormDefinitionId, ct).ConfigureAwait(false);
        return Result.Success(ToDto(v, def));
    }

    /// <summary>
    /// 儲存草稿：同一張表單同時只有一個開放版本（草稿 / 待審 / 駁回）。沒有開放版本時自動建立新版本號（以傳入內容為起點）。
    /// 待審中的版本不可修改，須先撤回。
    /// </summary>
    public async Task<Result<FormVersionDto>> SaveDraftAsync(Guid formId, SaveDraftRequest request, DfmActor actor, CancellationToken ct)
    {
        var def = await db.FormDefinitions.FirstOrDefaultAsync(f => f.Id == formId, ct).ConfigureAwait(false);
        if (def is null) return Result.Failure<FormVersionDto>(DfmErrors.FormNotFound);

        var builder = request.Builder ?? new FormBuilderModel();
        builder.FormCode = def.Code;
        var json = DynamicFormJson.Serialize(builder);
        if (BuilderLimitError(builder, json) is { } tooBig)
            return Result.Failure<FormVersionDto>(DfmErrors.Validation(tooBig));

        var open = await db.FormVersions
            .Where(v => v.FormDefinitionId == formId
                        && (v.Status == FormVersionStatus.Draft || v.Status == FormVersionStatus.PendingApproval || v.Status == FormVersionStatus.Rejected))
            .OrderByDescending(v => v.VersionNumber)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);

        var now = clock.GetUtcNow();
        if (open is null)
        {
            def.LatestVersionNumber += 1;
            open = new FormVersion
            {
                FormDefinitionId = def.Id,
                VersionNumber = def.LatestVersionNumber,
                CreatedBy = actor.UserName,
                CreatedAtUtc = now,
            };
            db.FormVersions.Add(open);
        }
        else if (open.Status == FormVersionStatus.PendingApproval)
        {
            return Result.Failure<FormVersionDto>(Error.Conflict("DFM.VERSION_PENDING", $"第 {open.VersionNumber} 版待審核中，請先撤回後再修改。"));
        }
        else if (!string.IsNullOrEmpty(request.RowVersion) && !RowVersionMatches(open.RowVersion, request.RowVersion))
        {
            // 同一表單只有一個開放草稿：他人已儲存過就不可無聲覆寫
            return Result.Failure<FormVersionDto>(DfmErrors.Concurrency);
        }

        open.Status = FormVersionStatus.Draft;
        open.BuilderJson = json;
        open.ChangeNote = request.ChangeNote?.Trim() ?? open.ChangeNote;
        open.SchemaJson = null;
        open.SchemaHash = null;
        open.UpdatedBy = actor.UserName;
        open.UpdatedAtUtc = now;

        try { await db.SaveChangesAsync(ct).ConfigureAwait(false); }
        catch (DbUpdateConcurrencyException) { return Result.Failure<FormVersionDto>(DfmErrors.Concurrency); }
        catch (DbUpdateException) { return Result.Failure<FormVersionDto>(DfmErrors.Concurrency); }
        return Result.Success(ToDto(open, def));
    }

    private const int MaxBuilderFields = 500;
    private const int MaxBuilderRules = 200;

    /// <summary>設計內容的大小與規模上限（SaveDraft 與 Compile 共用，避免以巨大輸入耗盡 CPU / 記憶體）。回傳 null 表示通過。</summary>
    private string? BuilderLimitError(FormBuilderModel builder, string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > Options.MaxBuilderBytes) return "表單設計內容過大。";
        var fields = builder.AllFields().Sum(f => 1 + (f.Columns?.Count ?? 0));
        if (fields > MaxBuilderFields) return $"欄位數量過多（上限 {MaxBuilderFields}）。";
        if (builder.ValidationRules.Count > MaxBuilderRules) return $"驗證規則過多（上限 {MaxBuilderRules}）。";
        return null;
    }

    private static bool RowVersionMatches(byte[] current, string provided)
    {
        try { return (current ?? []).AsSpan().SequenceEqual(Convert.FromBase64String(provided)); }
        catch (FormatException) { return false; }
    }

    /// <summary>編譯（不寫入）：供設計器即時檢查與預覽。</summary>
    public CompileResultDto Compile(FormBuilderModel builder)
    {
        if (BuilderLimitError(builder, DynamicFormJson.Serialize(builder)) is { } tooBig)
            return new CompileResultDto(false, [new FormCompileError("_form", tooBig)], null);

        var result = FormBuilderCompiler.Compile(builder, CompileOptions());
        return new CompileResultDto(result.Success, result.Errors, result.Schema);
    }

    /// <summary>送審：伺服器重新編譯並鎖定 SchemaJson；未啟用審核時直接發佈。</summary>
    public async Task<Result<FormVersionDto>> SubmitVersionAsync(Guid versionId, SubmitVersionRequest request, DfmActor actor, CancellationToken ct)
    {
        var v = await db.FormVersions.FirstOrDefaultAsync(x => x.Id == versionId, ct).ConfigureAwait(false);
        if (v is null) return Result.Failure<FormVersionDto>(DfmErrors.VersionNotFound);
        if (!DfmRules.IsEditable(v.Status))
            return Result.Failure<FormVersionDto>(Error.Conflict("DFM.VERSION_STATE", "只有草稿或已駁回的版本可以送審。"));
        var def = await db.FormDefinitions.FirstAsync(f => f.Id == v.FormDefinitionId, ct).ConfigureAwait(false);

        var builder = DynamicFormJson.DeserializeBuilder(v.BuilderJson);
        builder.FormCode = def.Code;
        var compiled = FormBuilderCompiler.Compile(builder, CompileOptions());
        if (!compiled.Success)
            return Result.Failure<FormVersionDto>(DfmErrors.Fields(compiled.Errors
                .GroupBy(e => e.Path).Select(g => new KeyValuePair<string, List<string>>(g.Key, g.Select(e => e.Message).ToList()))));

        var schemaJson = DynamicFormJson.Serialize(compiled.Schema!);
        var now = clock.GetUtcNow();
        v.SchemaJson = schemaJson;
        v.SchemaHash = DfmSchemaCache.Hash(schemaJson);
        v.ChangeNote = string.IsNullOrWhiteSpace(request.ChangeNote) ? v.ChangeNote : request.ChangeNote.Trim();
        v.SubmittedBy = actor.UserName;
        v.SubmittedById = actor.UserId;
        v.SubmittedAtUtc = now;
        v.ReviewedBy = null;
        v.ReviewedById = null;
        v.ReviewedAtUtc = null;
        v.ReviewComment = null;
        v.Status = FormVersionStatus.PendingApproval;
        v.UpdatedBy = actor.UserName;
        v.UpdatedAtUtc = now;

        var published = false;
        var requireApproval = await RequireApprovalAsync(ct).ConfigureAwait(false);
        if (!requireApproval)
        {
            await PublishAsync(v, def, actor, "未啟用審核，送出即發佈", now, ct).ConfigureAwait(false);
            published = true;
        }

        try { await db.SaveChangesAsync(ct).ConfigureAwait(false); }
        catch (DbUpdateConcurrencyException) { return Result.Failure<FormVersionDto>(DfmErrors.Concurrency); }
        if (published) auditor.Record(DfmAuditActions.VersionAutoPublish, true, actor, "未經審核直接發佈表單 {FormCode} 第 {Version} 版", def.Code, v.VersionNumber);

        if (requireApproval && await WorkflowLauncherAsync(ct).ConfigureAwait(false) is { } launcher)
        {
            // 版本先以待審狀態落庫，再起單；起單失敗則退回草稿，避免出現無人可簽的待審版本
            var started = await launcher.StartAsync(new WorkflowStartRequest
            {
                DefinitionKey = WorkflowDefinitionKey,
                BusinessModule = WorkflowModule,
                BusinessKey = WorkflowKey(v.Id),
                Title = $"表單 {def.Code}「{def.Name}」第 {v.VersionNumber} 版發佈核准",
                InitiatorUserId = actor.UserId,
                InitiatorName = actor.UserName,
                BusinessUrl = $"/sgs.modules.dfm/forms/{def.Id}/design",
                Variables = new Dictionary<string, object?>
                {
                    ["businessType"] = "DFM",
                    ["formCode"] = def.Code,
                    ["version"] = v.VersionNumber,
                    ["categoryCode"] = def.CategoryCode
                }
            }, ct).ConfigureAwait(false);

            if (!started.Started)
            {
                v.Status = FormVersionStatus.Draft;
                v.SchemaJson = null;
                v.SchemaHash = null;
                v.SubmittedBy = null;
                v.SubmittedById = null;
                v.SubmittedAtUtc = null;
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                return Result.Failure<FormVersionDto>(Error.Unprocessable("DFM.WORKFLOW_START", $"無法啟動簽核流程：{started.Error}"));
            }

            auditor.Record(DfmAuditActions.VersionApprove, true, actor, "表單 {FormCode} 第 {Version} 版送審並啟動工作流程 {ProcessId}", def.Code, v.VersionNumber, started.ProcessId);
        }

        return Result.Success(ToDto(v, def));
    }

    /// <summary>撤回待審版本（僅送審者本人），回到草稿。</summary>
    public async Task<Result<FormVersionDto>> CancelVersionAsync(Guid versionId, DfmActor actor, CancellationToken ct)
    {
        var v = await db.FormVersions.FirstOrDefaultAsync(x => x.Id == versionId, ct).ConfigureAwait(false);
        if (v is null) return Result.Failure<FormVersionDto>(DfmErrors.VersionNotFound);
        if (v.Status != FormVersionStatus.PendingApproval)
            return Result.Failure<FormVersionDto>(Error.Conflict("DFM.VERSION_STATE", "只有待審核的版本可以撤回。"));
        if (!DfmRules.IsSelfApproval(v.SubmittedById, v.SubmittedBy, actor.UserId, actor.UserName))
            return Result.Failure<FormVersionDto>(DfmErrors.Forbidden("只有送審者可以撤回。"));

        // 走工作流程的版本：一併抽單（結案事件 Withdrawn 由處理器冪等忽略）
        if (services.GetService(typeof(IWorkflowLauncher)) is IWorkflowLauncher { IsAvailable: true } launcher)
            await launcher.WithdrawAsync(WorkflowModule, WorkflowKey(v.Id), actor.UserId, "送審者撤回表單版本", ct).ConfigureAwait(false);

        v.Status = FormVersionStatus.Draft;
        v.SchemaJson = null;
        v.SchemaHash = null;
        v.UpdatedBy = actor.UserName;
        v.UpdatedAtUtc = clock.GetUtcNow();
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        var def = await db.FormDefinitions.AsNoTracking().FirstAsync(f => f.Id == v.FormDefinitionId, ct).ConfigureAwait(false);
        return Result.Success(ToDto(v, def));
    }

    /// <summary>核准並發佈：送審者不可核准自己的版本（職責分離）；前一個已發佈版本自動封存。</summary>
    public async Task<Result<FormVersionDto>> ApproveAsync(Guid versionId, ReviewRequest request, DfmActor actor, CancellationToken ct)
    {
        var v = await db.FormVersions.FirstOrDefaultAsync(x => x.Id == versionId, ct).ConfigureAwait(false);
        if (v is null) return Result.Failure<FormVersionDto>(DfmErrors.VersionNotFound);
        if (v.Status != FormVersionStatus.PendingApproval)
            return Result.Failure<FormVersionDto>(Error.Conflict("DFM.VERSION_STATE", "只有待審核的版本可以核准。"));
        if (await InWorkflowAsync(v.Id, ct).ConfigureAwait(false))
            return Result.Failure<FormVersionDto>(Error.Conflict("DFM.IN_WORKFLOW", "此版本正在工作流程簽核中，請至「我的待辦」簽核。"));
        if (await RequireApprovalAsync(ct).ConfigureAwait(false) && DfmRules.IsSelfApproval(v.SubmittedById, v.SubmittedBy, actor.UserId, actor.UserName))
        {
            auditor.Record(DfmAuditActions.VersionApprove, false, actor, "嘗試核准自己送審的版本 {VersionId}（職責分離拒絕）", v.Id);
            return Result.Failure<FormVersionDto>(DfmErrors.Forbidden("送審者不可核准自己的版本（職責分離）。"));
        }

        var def = await db.FormDefinitions.FirstAsync(f => f.Id == v.FormDefinitionId, ct).ConfigureAwait(false);
        await PublishAsync(v, def, actor, request.Comment, clock.GetUtcNow(), ct).ConfigureAwait(false);

        try { await db.SaveChangesAsync(ct).ConfigureAwait(false); }
        catch (DbUpdateConcurrencyException) { return Result.Failure<FormVersionDto>(DfmErrors.Concurrency); }
        auditor.Record(DfmAuditActions.VersionApprove, true, actor, "核准並發佈表單 {FormCode} 第 {Version} 版（送審者 {SubmittedBy}）", def.Code, v.VersionNumber, v.SubmittedBy);
        return Result.Success(ToDto(v, def));
    }

    public async Task<Result<FormVersionDto>> RejectAsync(Guid versionId, ReviewRequest request, DfmActor actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Comment)) return Result.Failure<FormVersionDto>(DfmErrors.Validation("駁回須填寫理由。"));
        var v = await db.FormVersions.FirstOrDefaultAsync(x => x.Id == versionId, ct).ConfigureAwait(false);
        if (v is null) return Result.Failure<FormVersionDto>(DfmErrors.VersionNotFound);
        if (v.Status != FormVersionStatus.PendingApproval)
            return Result.Failure<FormVersionDto>(Error.Conflict("DFM.VERSION_STATE", "只有待審核的版本可以駁回。"));
        if (await InWorkflowAsync(v.Id, ct).ConfigureAwait(false))
            return Result.Failure<FormVersionDto>(Error.Conflict("DFM.IN_WORKFLOW", "此版本正在工作流程簽核中，請至「我的待辦」簽核。"));
        if (await RequireApprovalAsync(ct).ConfigureAwait(false) && DfmRules.IsSelfApproval(v.SubmittedById, v.SubmittedBy, actor.UserId, actor.UserName))
        {
            auditor.Record(DfmAuditActions.VersionReject, false, actor, "嘗試駁回自己送審的版本 {VersionId}（職責分離拒絕）", v.Id);
            return Result.Failure<FormVersionDto>(DfmErrors.Forbidden("送審者不可審核自己的版本（職責分離）。"));
        }

        var now = clock.GetUtcNow();
        v.Status = FormVersionStatus.Rejected;
        v.ReviewedBy = actor.UserName;
        v.ReviewedById = actor.UserId;
        v.ReviewedAtUtc = now;
        v.ReviewComment = request.Comment.Trim();
        v.SchemaJson = null;
        v.SchemaHash = null;
        v.UpdatedBy = actor.UserName;
        v.UpdatedAtUtc = now;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        var def = await db.FormDefinitions.AsNoTracking().FirstAsync(f => f.Id == v.FormDefinitionId, ct).ConfigureAwait(false);
        auditor.Record(DfmAuditActions.VersionReject, true, actor, "駁回表單 {FormCode} 第 {Version} 版（送審者 {SubmittedBy}）", def.Code, v.VersionNumber, v.SubmittedBy);
        return Result.Success(ToDto(v, def));
    }

    /// <summary>捨棄草稿（從未發佈的開放版本，不含待審）。</summary>
    public async Task<Result<bool>> DiscardDraftAsync(Guid versionId, CancellationToken ct)
    {
        var v = await db.FormVersions.FirstOrDefaultAsync(x => x.Id == versionId, ct).ConfigureAwait(false);
        if (v is null) return Result.Failure<bool>(DfmErrors.VersionNotFound);
        if (!DfmRules.IsEditable(v.Status))
            return Result.Failure<bool>(Error.Conflict("DFM.VERSION_STATE", "只有草稿或已駁回的版本可以捨棄。"));
        var def = await db.FormDefinitions.FirstAsync(f => f.Id == v.FormDefinitionId, ct).ConfigureAwait(false);
        if (def.PublishedVersionId is null && v.VersionNumber == 1)
            return Result.Failure<bool>(Error.Conflict("DFM.VERSION_LAST", "表單尚未發佈過，不可捨棄唯一的草稿；若不需要請停用表單。"));

        db.FormVersions.Remove(v);
        if (def.LatestVersionNumber == v.VersionNumber) def.LatestVersionNumber -= 1;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return Result.Success(true);
    }

    /// <summary>
    /// 工作流程結案回呼（冪等）：核准 → 發佈（舊版封存）；駁回 → 已駁回；抽單 → 回到草稿。
    /// 版本已不在待審狀態（例如重送或已處理）時不做任何事。
    /// </summary>
    public async Task ApplyWorkflowOutcomeAsync(WorkflowCompletedEvent completed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(completed);
        if (!Guid.TryParseExact(completed.BusinessKey, "N", out var versionId)) return;

        var v = await db.FormVersions.FirstOrDefaultAsync(x => x.Id == versionId, ct).ConfigureAwait(false);
        if (v is null || v.Status != FormVersionStatus.PendingApproval) return;
        // 同一版本已重新送審且有新的進行中流程：此為舊流程的過期事件，忽略
        if (await InWorkflowAsync(versionId, ct).ConfigureAwait(false)) return;
        var def = await db.FormDefinitions.FirstAsync(f => f.Id == v.FormDefinitionId, ct).ConfigureAwait(false);

        var actor = new DfmActor(completed.DecidedByUserId ?? "WORKFLOW", completed.DecidedByName ?? "工作流程", new HashSet<string>());
        var now = clock.GetUtcNow();
        switch (completed.Outcome)
        {
            case WorkflowOutcome.Approved:
                await PublishAsync(v, def, actor, completed.FinalComment, now, ct).ConfigureAwait(false);
                break;
            case WorkflowOutcome.Rejected:
                v.Status = FormVersionStatus.Rejected;
                v.ReviewedBy = actor.UserName;
                v.ReviewedById = actor.UserId;
                v.ReviewedAtUtc = now;
                v.ReviewComment = string.IsNullOrWhiteSpace(completed.FinalComment) ? "工作流程駁回" : completed.FinalComment.Trim();
                v.SchemaJson = null;
                v.SchemaHash = null;
                v.UpdatedBy = actor.UserName;
                v.UpdatedAtUtc = now;
                break;
            default:
                v.Status = FormVersionStatus.Draft;
                v.SchemaJson = null;
                v.SchemaHash = null;
                v.UpdatedBy = actor.UserName;
                v.UpdatedAtUtc = now;
                break;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        auditor.Record(completed.Outcome == WorkflowOutcome.Rejected ? DfmAuditActions.VersionReject : DfmAuditActions.VersionApprove, true, actor,
            "工作流程 {ProcessId} 結案（{Outcome}）：表單 {FormCode} 第 {Version} 版", completed.ProcessId, completed.Outcome, def.Code, v.VersionNumber);
    }

    private async Task PublishAsync(FormVersion v, FormDefinition def, DfmActor actor, string? comment, DateTimeOffset now, CancellationToken ct)
    {
        if (def.PublishedVersionId is { } previousId && previousId != v.Id)
        {
            var previous = await db.FormVersions.FirstOrDefaultAsync(x => x.Id == previousId, ct).ConfigureAwait(false);
            if (previous is not null)
            {
                previous.Status = FormVersionStatus.Archived;
                previous.UpdatedBy = actor.UserName;
                previous.UpdatedAtUtc = now;
            }
        }
        v.Status = FormVersionStatus.Published;
        v.ReviewedBy = actor.UserName;
        v.ReviewedById = actor.UserId;
        v.ReviewedAtUtc = now;
        v.ReviewComment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        v.PublishedAtUtc = now;
        def.PublishedVersionId = v.Id;
        def.PublishedVersionNumber = v.VersionNumber;
        def.UpdatedBy = actor.UserName;
        def.UpdatedAtUtc = now;
    }

    // ===================== 範本 =====================

    public async Task<IReadOnlyList<TemplateSummaryDto>> ListTemplatesAsync(bool includeDisabled, CancellationToken ct)
    {
        var q = db.Templates.AsNoTracking();
        if (!includeDisabled) q = q.Where(t => t.IsEnabled);
        var rows = await q.OrderBy(t => t.CategoryCode).ThenBy(t => t.Name).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(ToSummary).ToList();
    }

    public async Task<Result<TemplateDto>> GetTemplateAsync(Guid id, CancellationToken ct)
    {
        var t = await db.Templates.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        return t is null
            ? Result.Failure<TemplateDto>(DfmErrors.TemplateNotFound)
            : Result.Success(new TemplateDto(ToSummary(t), DynamicFormJson.DeserializeBuilder(t.BuilderJson)));
    }

    public async Task<Result<TemplateDto>> SaveTemplateAsync(Guid? id, TemplateInput input, DfmActor actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return Result.Failure<TemplateDto>(DfmErrors.Validation("請填寫範本名稱。"));
        var name = input.Name.Trim();
        if (await db.Templates.AnyAsync(t => t.Name == name && t.Id != id, ct).ConfigureAwait(false))
            return Result.Failure<TemplateDto>(Error.Conflict("DFM.TEMPLATE_DUPLICATE", "範本名稱已存在。"));

        var builder = input.Builder ?? new FormBuilderModel();
        builder.FormCode = string.Empty;
        var json = DynamicFormJson.Serialize(builder);
        if (Encoding.UTF8.GetByteCount(json) > Options.MaxBuilderBytes)
            return Result.Failure<TemplateDto>(DfmErrors.Validation("範本內容過大。"));

        var now = clock.GetUtcNow();
        FormTemplate? t;
        if (id is { } existing)
        {
            t = await db.Templates.FirstOrDefaultAsync(x => x.Id == existing, ct).ConfigureAwait(false);
            if (t is null) return Result.Failure<TemplateDto>(DfmErrors.TemplateNotFound);
            t.UpdatedBy = actor.UserName;
            t.UpdatedAtUtc = now;
        }
        else
        {
            t = new FormTemplate { CreatedBy = actor.UserName, CreatedAtUtc = now };
            db.Templates.Add(t);
        }
        t.Name = name;
        t.Description = input.Description?.Trim();
        t.CategoryCode = input.CategoryCode?.Trim();
        t.IsEnabled = input.IsEnabled;
        t.BuilderJson = json;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return Result.Success(new TemplateDto(ToSummary(t), builder));
    }

    public async Task<Result<TemplateDto>> CreateTemplateFromVersionAsync(CreateTemplateFromVersionRequest request, DfmActor actor, CancellationToken ct)
    {
        var v = await db.FormVersions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.VersionId, ct).ConfigureAwait(false);
        if (v is null) return Result.Failure<TemplateDto>(DfmErrors.VersionNotFound);
        return await SaveTemplateAsync(null, new TemplateInput
        {
            Name = request.Name,
            Description = request.Description,
            Builder = DynamicFormJson.DeserializeBuilder(v.BuilderJson),
        }, actor, ct).ConfigureAwait(false);
    }

    public async Task<Result<bool>> DeleteTemplateAsync(Guid id, CancellationToken ct)
    {
        var t = await db.Templates.FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (t is null) return Result.Failure<bool>(DfmErrors.TemplateNotFound);
        db.Templates.Remove(t);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return Result.Success(true);
    }

    // ===================== 共用 =====================

    public FormCompileOptions CompileOptions() => new()
    {
        KnownDataSources = dataSources.KnownDataSources,
        KnownAsyncFunctions = dataSources.KnownAsyncFunctions,
    };

    private async Task<(Guid Id, FormVersionStatus Status)?> OpenVersionAsync(Guid formId, CancellationToken ct)
    {
        var open = await db.FormVersions.AsNoTracking()
            .Where(v => v.FormDefinitionId == formId
                        && (v.Status == FormVersionStatus.Draft || v.Status == FormVersionStatus.PendingApproval || v.Status == FormVersionStatus.Rejected))
            .Select(v => new { v.Id, v.Status })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return open is null ? null : (open.Id, open.Status);
    }

    internal static (int Page, int Size) Paging(int page, int size) => (Math.Max(1, page), Math.Clamp(size, 1, 200));

    private static FormDefinitionDto ToDto(FormDefinition f, (Guid Id, FormVersionStatus Status)? open) => new(
        f.Id, f.Code, f.Name, f.Description, f.CategoryCode, f.AllowedRoles, f.IsEnabled,
        f.PublishedVersionId, f.PublishedVersionNumber, f.LatestVersionNumber,
        open?.Status, open?.Id,
        f.DocNoPrefix, f.DocNoDateFormat, f.DocNoSeqDigits, f.CreatedBy, f.CreatedAtUtc, f.UpdatedAtUtc);

    private static FormVersionSummaryDto ToSummary(FormVersion v, FormDefinition f) => new(
        v.Id, v.FormDefinitionId, f.Code, f.Name, v.VersionNumber, v.Status, v.ChangeNote,
        v.SubmittedBy, v.SubmittedAtUtc, v.ReviewedBy, v.ReviewedAtUtc, v.ReviewComment, v.PublishedAtUtc,
        v.CreatedBy, v.CreatedAtUtc, v.UpdatedAtUtc);

    private static FormVersionDto ToDto(FormVersion v, FormDefinition f)
    {
        FormSchema? schema = null;
        if (v.SchemaJson is not null)
        {
            try { schema = DynamicFormJson.DeserializeSchema(v.SchemaJson); }
            catch (JsonException) { schema = null; }
        }
        return new FormVersionDto(ToSummary(v, f), DynamicFormJson.DeserializeBuilder(v.BuilderJson), schema, v.SchemaHash,
            Convert.ToBase64String(v.RowVersion ?? []));
    }

    private static TemplateSummaryDto ToSummary(FormTemplate t) =>
        new(t.Id, t.Name, t.Description, t.CategoryCode, t.IsEnabled, t.CreatedAtUtc);
}
