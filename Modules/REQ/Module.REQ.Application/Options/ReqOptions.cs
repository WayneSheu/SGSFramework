using System.ComponentModel.DataAnnotations;

namespace SGS.Modules.REQ.Application.Options;

/// <summary>REQ 模組組態（section <c>Requirements</c>）；缺漏時使用預設值，數值超出範圍於啟動時失敗。</summary>
public sealed class ReqOptions
{
    public const string SectionName = "Requirements";

    /// <summary>單次送模型的原文分段上限（字元）；14B 模型 8K~16K context 建議 6000。</summary>
    [Range(1000, 60000)]
    public int ChunkChars { get; set; } = 6000;

    /// <summary>單份來源最多處理的分段數（超過截斷並提示，避免單一作業長時間佔用 GPU）。</summary>
    [Range(1, 200)]
    public int MaxChunks { get; set; } = 40;

    /// <summary>直接貼上文字的上限（字元）。</summary>
    [Range(1000, 1_000_000)]
    public int MaxPastedChars { get; set; } = 200_000;

    /// <summary>RFP 上傳大小上限（位元組）。</summary>
    [Range(1024, 100L * 1024 * 1024)]
    public long MaxUploadBytes { get; set; } = 30L * 1024 * 1024;

    /// <summary>AI 作業佇列容量（超過回 429）。</summary>
    [Range(1, 1000)]
    public int QueueCapacity { get; set; } = 50;

    /// <summary>
    /// 同時處理的 AI 作業數（1–16，預設 1）。單機單槽請維持 1；AiCompute:Nodes 登記了多個節點或支援批次的 vLLM 後再調高，
    /// 否則節點再多，本模組一次也只送出一筆。實際並行仍由算力排程控制。變更後須重新啟動。
    /// </summary>
    [Range(1, 16)]
    public int WorkerCount { get; set; } = 1;

    /// <summary>同一使用者同時排隊中的作業上限。</summary>
    [Range(1, 50)]
    public int MaxPendingJobsPerUser { get; set; } = 3;

    /// <summary>單一作業總逾時（分鐘），逾時轉 Fallback。</summary>
    [Range(1, 600)]
    public int JobTimeoutMinutes { get; set; } = 60;
}
