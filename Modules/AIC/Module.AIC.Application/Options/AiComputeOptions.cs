using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using SGS.Modules.AIC.Application.Strategies;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AIC.Application.Options;

/// <summary>AI 算力排程組態（區段 <c>AiCompute</c>）。未設定節點時等同單機單槽，行為與先前版本相同。</summary>
public sealed class AiComputeOptions
{
    public const string SectionName = "AiCompute";

    public Dictionary<string, AiNodeOptions> Nodes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>GPU 主機的硬體監控來源；只影響儀表板與示警，不影響派工。</summary>
    public Dictionary<string, AiHostOptions> Hosts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>節點選擇策略：<c>LeastLoaded</c>（預設）或 <c>VramBestFit</c>。</summary>
    [Required]
    public string NodeSelection { get; set; } = NodeSelectionKeys.LeastLoaded;

    /// <summary>保留給 Critical 的槽數；其他優先序不得佔用。</summary>
    [Range(0, 1000)]
    public int ReservedCriticalSlots { get; set; }

    /// <summary>每等待幾分鐘提升一級優先序（最高到 High），避免低優先序永遠排不到。</summary>
    [Range(1, 1440)]
    public int AgingMinutes { get; set; } = 30;

    /// <summary>KV Cache 使用率達此值時暫停派送新請求到該節點，避免引擎頻繁搶占。</summary>
    [Range(0.1, 1.0)]
    public double KvCacheLimit { get; set; } = 0.95;

    public AiPlacementOptions Placement { get; set; } = new();
    public AiTelemetryOptions Telemetry { get; set; } = new();
    public AiHardwareOptions Hardware { get; set; } = new();
    public AiTidalOptions Tidal { get; set; } = new();
    public AiBatchLeaseOptions BatchLease { get; set; } = new();
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AiNodeRole
{
    /// <summary>線上推論：接受所有優先序。</summary>
    Inference = 0,

    /// <summary>離峰專用：只接受 Low／Batch 推論與外部批次租約。</summary>
    Batch = 1,

    /// <summary>潮汐：尖峰為線上推論；離峰時段可出租給外部批次作業。</summary>
    Flex = 2
}

public enum AiNodeEngine
{
    /// <summary>LM Studio、Ollama 等 OpenAI 相容服務：只做健康檢查。</summary>
    OpenAiCompatible = 0,

    /// <summary>vLLM：另讀取 <c>/metrics</c>。</summary>
    Vllm = 1
}

/// <summary>一個推論端點。GPU 以 MIG／vGPU 切分時，每個切片各執行一個引擎並登記為一個節點。</summary>
public sealed class AiNodeOptions
{
    public bool Enabled { get; set; } = true;
    public AiNodeEngine Engine { get; set; } = AiNodeEngine.OpenAiCompatible;
    public string BaseUrl { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;

    /// <summary>僅允許環境變數注入：<c>AiCompute__Nodes__{名稱}__ApiKey</c>。</summary>
    public string? ApiKey { get; set; }

    /// <summary>可處理的模型等級；空白＝全部（不含視覺，視覺須明確列出）。</summary>
    public IList<AiModelTier> Tiers { get; set; } = [];

    public AiNodeRole Role { get; set; } = AiNodeRole.Inference;

    /// <summary>
    /// 同時送入引擎的請求數。vLLM 以 Continuous Batching 合併執行，建議不大於引擎的 <c>--max-num-seqs</c>；
    /// LM Studio 等單工引擎維持 1。
    /// </summary>
    [Range(1, 1024)]
    public int MaxConcurrency { get; set; } = 1;

    /// <summary>單一請求的 Token 上限（引擎的 context 長度）；0＝不檢查。</summary>
    [Range(0, 10_000_000)]
    public int MaxContextTokens { get; set; }

    /// <summary>MIG 設定檔名稱，僅供顯示（例如 <c>3g.40gb</c>）；切分由維運執行。</summary>
    public string? MigProfile { get; set; }

    [Range(0, 10_000)]
    public double VramGb { get; set; }

    /// <summary>選用：DCGM exporter 的 metrics 位址。</summary>
    public string? DcgmMetricsUrl { get; set; }

    /// <summary>DCGM 指標的 <c>gpu</c> 標籤值；一個引擎使用多張 GPU 時以逗號分隔（例如 <c>0,1</c>）。</summary>
    public string? DcgmGpu { get; set; }

    /// <summary>DCGM 指標的 <c>GPU_I_ID</c> 標籤值（MIG 切片）。</summary>
    public string? DcgmGpuInstance { get; set; }
}

/// <summary>一台 GPU 主機。節點的 <see cref="AiNodeOptions.DcgmMetricsUrl"/> 相同者視為在這台主機上執行。</summary>
public sealed class AiHostOptions
{
    /// <summary>DCGM exporter 的 metrics 位址。</summary>
    public string? DcgmMetricsUrl { get; set; }

    /// <summary>windows_exporter 的 metrics 位址（須啟用 <c>gpu</c> collector），用於 Windows 上的 Intel 等 GPU；不可與 DCGM 併用。</summary>
    public string? WindowsExporterMetricsUrl { get; set; }

    /// <summary>node_exporter 的 metrics 位址，用於 InfiniBand 流量。</summary>
    public string? NodeExporterMetricsUrl { get; set; }

    /// <summary>機櫃名稱，用於 GPU 功耗合計。</summary>
    [StringLength(50)]
    public string? Rack { get; set; }

    /// <summary>DCGM 未提供降頻溫度時使用的數值；兩者皆無則不判斷過熱。</summary>
    [Range(40, 150)]
    public double? SlowdownTemperatureC { get; set; }
}

public sealed class AiHardwareOptions
{
    /// <summary>距離降頻溫度幾度以內顯示警告。</summary>
    [Range(1, 50)]
    public double WarningMarginC { get; set; } = 10;

    /// <summary>GPU 使用率低於此值才算閒置。</summary>
    [Range(0.0, 1.0)]
    public double IdleUtilization { get; set; } = 0.05;
}

public sealed class AiPlacementOptions
{
    /// <summary>地端／雲端分流：<c>LocalOnly</c>（預設）、<c>LocalFirstBurst</c>、<c>OffPeakLocal</c>。</summary>
    [Required]
    public string Strategy { get; set; } = PlacementStrategyKeys.LocalOnly;

    /// <summary>等待數達此值視為滿載。</summary>
    [Range(1, 10_000)]
    public int EnterQueueLength { get; set; } = 4;

    /// <summary>等待數降到此值以下才解除；必須小於 <see cref="EnterQueueLength"/>。</summary>
    [Range(0, 10_000)]
    public int ExitQueueLength { get; set; } = 1;

    /// <summary>預估或實際等待達此秒數視為滿載。</summary>
    [Range(1, 86_400)]
    public int EnterWaitSeconds { get; set; } = 120;

    [Range(0, 86_400)]
    public int ExitWaitSeconds { get; set; } = 30;

    /// <summary>最後一次滿載後至少維持溢出多久，避免來回切換。</summary>
    [Range(0, 86_400)]
    public int CooldownSeconds { get; set; } = 120;
}

public sealed class AiTelemetryOptions
{
    [Range(2, 3600)]
    public int IntervalSeconds { get; set; } = 10;

    /// <summary>指標超過此秒數未更新即不採用，改以本機計數判斷。</summary>
    [Range(5, 86_400)]
    public int StaleSeconds { get; set; } = 60;

    /// <summary>連續失敗幾次後停止派工。</summary>
    [Range(1, 100)]
    public int FailureThreshold { get; set; } = 3;

    [Range(1, 60)]
    public int TimeoutSeconds { get; set; } = 5;
}

public enum AiTidalDays
{
    Any = 0,
    Workday = 1,
    Holiday = 2
}

/// <summary>離峰時段（台灣時間）。<see cref="End"/> 小於等於 <see cref="Start"/> 表示跨日，以開始日判斷日別。</summary>
public sealed class AiTidalWindow
{
    public AiTidalDays Days { get; set; } = AiTidalDays.Any;
    public TimeOnly Start { get; set; }
    public TimeOnly End { get; set; }
}

public sealed class AiTidalOptions
{
    /// <summary>離峰時段；空白＝沒有離峰，Flex 節點一律作線上推論。</summary>
    public IList<AiTidalWindow> OffPeak { get; set; } = [];

    /// <summary>離峰結束前幾分鐘要求外部作業交還節點。</summary>
    [Range(0, 720)]
    public int YieldLeadMinutes { get; set; } = 30;
}

public sealed class AiBatchLeaseOptions
{
    /// <summary>超過此秒數沒有心跳即視為外部作業已中止。</summary>
    [Range(30, 3600)]
    public int HeartbeatTimeoutSeconds { get; set; } = 180;
}

public sealed class AiComputeOptionsValidator : IValidateOptions<AiComputeOptions>
{
    public ValidateOptionsResult Validate(string? name, AiComputeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new List<string>();
        void Check(object section, string path)
        {
            var results = new List<ValidationResult>();
            Validator.TryValidateObject(section, new ValidationContext(section), results, validateAllProperties: true);
            errors.AddRange(results.Select(r => $"{path}：{r.ErrorMessage}"));
        }

        Check(options.Placement, "AiCompute:Placement");
        Check(options.Telemetry, "AiCompute:Telemetry");
        Check(options.Hardware, "AiCompute:Hardware");
        Check(options.Tidal, "AiCompute:Tidal");
        Check(options.BatchLease, "AiCompute:BatchLease");
        if (!NodeSelectionKeys.All.Contains(options.NodeSelection, StringComparer.Ordinal))
            errors.Add($"AiCompute:NodeSelection 必須是 {string.Join("、", NodeSelectionKeys.All)}。");
        if (!PlacementStrategyKeys.All.Contains(options.Placement.Strategy, StringComparer.Ordinal))
            errors.Add($"AiCompute:Placement:Strategy 必須是 {string.Join("、", PlacementStrategyKeys.All)}。");
        if (options.Placement.ExitQueueLength >= options.Placement.EnterQueueLength || options.Placement.ExitWaitSeconds >= options.Placement.EnterWaitSeconds)
            errors.Add("AiCompute:Placement 的解除門檻必須小於進入門檻。");

        foreach (var (key, host) in options.Hosts)
        {
            Check(host, $"AiCompute:Hosts:{key}");
            string?[] urls = [host.DcgmMetricsUrl, host.WindowsExporterMetricsUrl, host.NodeExporterMetricsUrl];
            if (urls.All(string.IsNullOrWhiteSpace)) errors.Add($"AiCompute:Hosts:{key} 至少要設定一個指標位址。");
            if (!string.IsNullOrWhiteSpace(host.DcgmMetricsUrl) && !string.IsNullOrWhiteSpace(host.WindowsExporterMetricsUrl))
                errors.Add($"AiCompute:Hosts:{key} 的 DcgmMetricsUrl 與 WindowsExporterMetricsUrl 只能擇一。");
            if (urls.Any(u => !string.IsNullOrWhiteSpace(u) && !InternalUrlRules.IsAllowed(u))) errors.Add($"AiCompute:Hosts:{key} 的指標位址必須是本機或內網位址。");
        }

        var nodes = options.Nodes.Where(n => n.Value.Enabled).ToList();
        foreach (var (key, node) in nodes)
        {
            Check(node, $"AiCompute:Nodes:{key}");
            if (string.IsNullOrWhiteSpace(node.Model)) errors.Add($"AiCompute:Nodes:{key}:Model 不得為空。");
            if (!InternalUrlRules.IsAllowed(node.BaseUrl)) errors.Add($"AiCompute:Nodes:{key}:BaseUrl 必須是本機或內網位址。");
            if (!string.IsNullOrWhiteSpace(node.DcgmMetricsUrl) && !InternalUrlRules.IsAllowed(node.DcgmMetricsUrl))
                errors.Add($"AiCompute:Nodes:{key}:DcgmMetricsUrl 必須是本機或內網位址。");
        }
        if (nodes.Count > 0 && nodes.All(n => n.Value.Role != AiNodeRole.Inference))
            errors.Add("AiCompute:Nodes 至少要有一個 Inference 節點，離峰時段才有線上推論可用。");

        // 保留槽必須少於線上推論總槽數，否則一般請求永遠無法執行
        var slots = options.Nodes.Count == 0 ? 1 : nodes.Where(n => n.Value.Role == AiNodeRole.Inference).Sum(n => n.Value.MaxConcurrency);
        if (options.ReservedCriticalSlots > 0 && options.ReservedCriticalSlots >= slots)
            errors.Add($"AiCompute:ReservedCriticalSlots 必須小於 Inference 節點總槽數（{slots}）。");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
