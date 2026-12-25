using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Infrastructure.Configurations;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.UserNotifications;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>交易工具：關聯式資料庫走 ExecutionStrategy + 明確交易；InMemory（單元測試）直接執行</summary>
public static class WflTransaction
{
    public static async Task<T> RunAsync<T>(WFLDbContext db, Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(work);
        if (!db.Database.IsRelational()) return await work(ct).ConfigureAwait(false);

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async token =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token).ConfigureAwait(false);
            var result = await work(token).ConfigureAwait(false);
            await tx.CommitAsync(token).ConfigureAwait(false);
            return result;
        }, ct).ConfigureAwait(false);
    }

    public static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is SqlException { Number: 2601 or 2627 };
}

/// <summary>通知發送（交易提交後呼叫；失敗只記錄，不影響已完成的簽核）</summary>
public sealed class WflNotifier(IUserNotificationPublisher publisher, ILogger<WflNotifier> logger)
{
    public async Task FlushAsync(PendingNotifications pending, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pending);
        foreach (var request in pending.Items)
        {
            try
            {
                await publisher.PublishAsync(request, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "[WFL] 發送簽核通知失敗（{SourceRef}）。", request.SourceRef);
            }
        }
    }
}

/// <summary>自建輕量流程引擎（<see cref="IWorkflowEngine"/> 的 M1 實作；日後可替換為 Elsa 而不影響業務模組）</summary>
public sealed class LightweightWorkflowEngine(
    WFLDbContext db,
    WorkflowRuntime runtime,
    WflNotifier notifier,
    TimeProvider clock,
    ILogger<LightweightWorkflowEngine> logger) : IWorkflowEngine
{
    public string EngineName => "SGS.Lightweight";

    public async Task<WorkflowStartResult> StartAsync(WorkflowStartRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var validation = ValidateRequest(request);
        if (validation is not null) return WorkflowStartResult.Fail(validation);

        var pending = new PendingNotifications();
        WorkflowStartResult result;
        try
        {
            result = await WflTransaction.RunAsync(db, async ct =>
            {
                var def = await db.Definitions.AsNoTracking()
                    .Where(d => d.DefinitionKey == request.DefinitionKey && d.Status == DefinitionStatus.Published)
                    .Select(d => new { d.Id, d.Version })
                    .FirstOrDefaultAsync(ct).ConfigureAwait(false);
                if (def is null) return WorkflowStartResult.Fail($"流程定義 {request.DefinitionKey} 尚未發佈。");

                var running = await db.Processes.AnyAsync(p => p.BusinessModule == request.BusinessModule
                    && p.BusinessKey == request.BusinessKey && p.Status == ProcessStatus.Running, ct).ConfigureAwait(false);
                if (running) return WorkflowStartResult.Fail("此業務單已有進行中的簽核流程。");

                var model = await runtime.LoadModelAsync(def.Id, ct).ConfigureAwait(false);
                if (model is null) return WorkflowStartResult.Fail("流程定義內容無法解析。");

                var variables = JsonSerializer.SerializeToNode(request.Variables, WorkflowModel.JsonOptions) ?? new JsonObject();
                var now = clock.GetUtcNow();

                // 重送串聯：同一業務單最近一次已結案（抽單或駁回）的流程
                var previous = await db.Processes.AsNoTracking()
                    .Where(p => p.BusinessModule == request.BusinessModule && p.BusinessKey == request.BusinessKey
                                && p.Status != ProcessStatus.Running && p.Status != ProcessStatus.Approved)
                    .OrderByDescending(p => p.CreatedAtUtc)
                    .Select(p => new { p.Id, p.ResubmitCount, p.Status })
                    .FirstOrDefaultAsync(ct).ConfigureAwait(false);
                var process = new WorkflowProcess
                {
                    Id = Guid.NewGuid(),
                    DefinitionId = def.Id,
                    DefinitionKey = request.DefinitionKey,
                    DefinitionVersion = def.Version,
                    BusinessModule = request.BusinessModule,
                    BusinessKey = request.BusinessKey,
                    Title = WorkflowRuntime.Truncate(request.Title, WflFieldLimits.Title) ?? request.BusinessKey,
                    BusinessUrl = NormalizeUrl(request.BusinessUrl),
                    InitiatorUserId = request.InitiatorUserId,
                    InitiatorName = WorkflowRuntime.Truncate(request.InitiatorName, WflFieldLimits.UserName),
                    Status = ProcessStatus.Running,
                    VariablesJson = variables.ToJsonString(),
                    PreviousProcessId = previous?.Id,
                    ResubmitCount = previous is null ? 0 : previous.ResubmitCount + 1,
                    CreatedAtUtc = now
                };
                db.Processes.Add(process);
                runtime.AddTimeline(process.Id, TimelineEvents.Started, model.StartNode, request.InitiatorUserId, request.InitiatorName,
                    $"以 {request.DefinitionKey} v{def.Version} 起單", now);
                if (previous is not null)
                {
                    runtime.AddTimeline(process.Id, TimelineEvents.Resubmitted, model.StartNode, request.InitiatorUserId, request.InitiatorName,
                        $"第 {process.ResubmitCount} 次重送（前次流程{WorkflowRuntime.OutcomeName(previous.Status)}）", now);
                }

                var error = await runtime.EnterAsync(process, WorkflowNavigator.FromStart(model, variables), pending, ct, model).ConfigureAwait(false);
                if (error is not null)
                {
                    db.ChangeTracker.Clear();
                    return WorkflowStartResult.Fail(error);
                }

                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                return WorkflowStartResult.Ok(process.Id);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (WflTransaction.IsUniqueViolation(ex))
        {
            return WorkflowStartResult.Fail("此業務單已有進行中的簽核流程。");
        }

        if (result.Started)
        {
            logger.LogInformation("[WFL] 起單 {DefinitionKey} {BusinessModule}/{BusinessKey} → {ProcessId}", request.DefinitionKey, request.BusinessModule, request.BusinessKey, result.ProcessId);
            await notifier.FlushAsync(pending, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>自建引擎的「喚醒」由 <see cref="ApprovalDecisionService"/> 在簽核交易內直接推進；此方法供未來外部引擎相容使用</summary>
    public Task ResumeAsync(Guid processId, string nodeId, string outcome, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("輕量引擎於簽核交易內直接推進，請改用簽核 API。");

    private static string? ValidateRequest(WorkflowStartRequest r)
    {
        if (!WorkflowDefinitionValidator.IsValidDefinitionKey(r.DefinitionKey)) return "流程定義鍵格式不正確。";
        if (string.IsNullOrWhiteSpace(r.BusinessModule) || r.BusinessModule.Length > WflFieldLimits.Module) return "來源模組代碼不正確。";
        if (string.IsNullOrWhiteSpace(r.BusinessKey) || r.BusinessKey.Length > WflFieldLimits.BusinessKey) return "業務單號不可空白且不可超過 64 字。";
        if (string.IsNullOrWhiteSpace(r.InitiatorUserId)) return "缺少申請人。";
        if (string.IsNullOrWhiteSpace(r.Title)) return "缺少流程標題。";
        return null;
    }

    /// <summary>只接受站內相對路徑（防止開放式重新導向）</summary>
    public static string? NormalizeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var u = url.Trim();
        if (!u.StartsWith('/') || u.StartsWith("//", StringComparison.Ordinal) || u.Contains('\\', StringComparison.Ordinal)) return null;
        return u.Length > WflFieldLimits.Url ? null : u;
    }
}

/// <summary><see cref="IWorkflowLauncher"/> 實作：覆蓋 Core 的 Null 實作，供其他模組起單、抽單與查詢狀態</summary>
public sealed class WorkflowLauncher(
    WFLDbContext db,
    IWorkflowEngine engine,
    WorkflowRuntime runtime,
    WflNotifier notifier) : IWorkflowLauncher
{
    public bool IsAvailable => true;

    public Task<bool> HasPublishedDefinitionAsync(string definitionKey, CancellationToken cancellationToken = default) =>
        db.Definitions.AsNoTracking().AnyAsync(d => d.DefinitionKey == definitionKey && d.Status == DefinitionStatus.Published, cancellationToken);

    public Task<WorkflowStartResult> StartAsync(WorkflowStartRequest request, CancellationToken cancellationToken = default) =>
        engine.StartAsync(request, cancellationToken);

    public async Task<bool> WithdrawAsync(string businessModule, string businessKey, string byUserId, string? reason, CancellationToken cancellationToken = default)
    {
        var processId = await db.Processes.AsNoTracking()
            .Where(p => p.BusinessModule == businessModule && p.BusinessKey == businessKey && p.Status == ProcessStatus.Running)
            .Select(p => (Guid?)p.Id)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (processId is null) return false;

        var pending = new PendingNotifications();
        var ok = await WithdrawCore(db, runtime, processId.Value, byUserId, null, reason, pending, cancellationToken).ConfigureAwait(false);
        if (ok) await notifier.FlushAsync(pending, cancellationToken).ConfigureAwait(false);
        return ok;
    }

    public async Task<WorkflowProcessState> GetStateAsync(string businessModule, string businessKey, CancellationToken cancellationToken = default)
    {
        var status = await db.Processes.AsNoTracking()
            .Where(p => p.BusinessModule == businessModule && p.BusinessKey == businessKey)
            .OrderByDescending(p => p.CreatedAtUtc)
            .Select(p => (ProcessStatus?)p.Status)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return status is null ? WorkflowProcessState.None : (WorkflowProcessState)(int)status.Value;
    }

    /// <summary>抽單核心：鎖定流程列 → 取消所有未決關卡與待辦 → 結案為 Withdrawn（Outbox 通知來源模組）</summary>
    internal static Task<bool> WithdrawCore(WFLDbContext db, WorkflowRuntime runtime, Guid processId, string byUserId, string? byName, string? reason,
        PendingNotifications pending, CancellationToken cancellationToken) =>
        WflTransaction.RunAsync(db, async ct =>
        {
            var process = await LockProcessAsync(db, processId, ct).ConfigureAwait(false);
            if (process is null || process.Status != ProcessStatus.Running) return false;

            await WithdrawLockedAsync(db, runtime, process, byUserId, byName, reason, pending, 0, ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>已鎖定流程的抽單：作廢關卡與待辦後結案，並連鎖作廢仍在進行的子流程（先父後子鎖定；子流程結案事件因父流程已結案而略過續行）</summary>
    private static async Task WithdrawLockedAsync(WFLDbContext db, WorkflowRuntime runtime, WorkflowProcess process, string byUserId, string? byName, string? reason,
        PendingNotifications pending, int depth, CancellationToken ct)
    {
        var steps = await db.Steps.Where(s => s.ProcessId == process.Id && s.Status == StepStatus.Pending).ToListAsync(ct).ConfigureAwait(false);
        foreach (var s in steps) s.Status = StepStatus.Cancelled;
        var tasks = await db.Tasks.Where(t => t.ProcessId == process.Id).ToListAsync(ct).ConfigureAwait(false);
        foreach (var t in tasks.Where(t => Rules.SignModeEvaluator.ShouldCancelOnFinal(t.Action))) t.Action = TaskAction.Cancelled;

        runtime.Complete(process, ProcessStatus.Withdrawn, byUserId, byName, reason, pending);

        if (depth >= WorkflowRuntime.MaxSubProcessDepth) return;
        var childIds = await db.Processes.AsNoTracking()
            .Where(p => p.ParentProcessId == process.Id && p.Status == ProcessStatus.Running).Select(p => p.Id).ToListAsync(ct).ConfigureAwait(false);
        foreach (var childId in childIds)
        {
            var child = await LockProcessAsync(db, childId, ct).ConfigureAwait(false);
            if (child is null || child.Status != ProcessStatus.Running) continue;
            await WithdrawLockedAsync(db, runtime, child, byUserId, byName, "父流程已抽單，連動作廢子流程", pending, depth + 1, ct).ConfigureAwait(false);
        }
    }

    /// <summary>以 UPDLOCK, ROWLOCK 鎖定關卡列（命中主鍵）；非 SQL Server 時一般查詢</summary>
    internal static async Task<ApprovalStep?> LockStepAsync(WFLDbContext db, Guid stepId, CancellationToken ct) =>
        db.Database.IsSqlServer()
            ? (await db.Steps.FromSqlInterpolated($"SELECT * FROM wf.ApprovalSteps WITH (UPDLOCK, ROWLOCK) WHERE Id = {stepId}")
                .ToListAsync(ct).ConfigureAwait(false)).FirstOrDefault()
            : await db.Steps.FirstOrDefaultAsync(s => s.Id == stepId, ct).ConfigureAwait(false);

    /// <summary>以 UPDLOCK, ROWLOCK 鎖定流程列（命中主鍵）；非 SQL Server 時一般查詢</summary>
    internal static async Task<WorkflowProcess?> LockProcessAsync(WFLDbContext db, Guid processId, CancellationToken ct) =>
        db.Database.IsSqlServer()
            ? (await db.Processes.FromSqlInterpolated($"SELECT * FROM wf.WorkflowProcess WITH (UPDLOCK, ROWLOCK) WHERE Id = {processId}")
                .ToListAsync(ct).ConfigureAwait(false)).FirstOrDefault()
            : await db.Processes.FirstOrDefaultAsync(p => p.Id == processId, ct).ConfigureAwait(false);
}
