namespace SGS.Modules.MTG.Application.Services;

/// <summary>
/// 本機模型算力互斥鎖（單一併行）：會議紀要產生與流程 AI 初審共用同一把，避免同時推論造成記憶體與延遲失控。
/// 紀要作業長時間持有；AI 初審只等待短時間，取不到就降級人工，不排隊。
/// </summary>
public sealed class AiComputeGate
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public Task<bool> TryEnterAsync(TimeSpan wait, CancellationToken cancellationToken) => _gate.WaitAsync(wait, cancellationToken);

    public Task EnterAsync(CancellationToken cancellationToken) => _gate.WaitAsync(cancellationToken);

    public void Exit() => _gate.Release();
}
