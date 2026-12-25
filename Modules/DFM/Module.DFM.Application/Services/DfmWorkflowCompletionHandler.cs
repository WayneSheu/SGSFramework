using SGSFramework.Core.Workflows;

namespace SGS.Modules.DFM.Application.Services;

/// <summary>
/// 工作流程結案處理器（BusinessModule = DFM）：由 SGS.Modules.WFL 的 Outbox 投遞，
/// 依流程結果發佈、駁回或退回草稿。冪等：版本已不在待審狀態時不做任何事。
/// </summary>
public sealed class DfmWorkflowCompletionHandler(FormCatalogService catalog) : IWorkflowCompletionHandler
{
    public string BusinessModule => FormCatalogService.WorkflowModule;

    public Task OnCompletedAsync(WorkflowCompletedEvent completed, CancellationToken cancellationToken = default) =>
        catalog.ApplyWorkflowOutcomeAsync(completed, cancellationToken);
}
