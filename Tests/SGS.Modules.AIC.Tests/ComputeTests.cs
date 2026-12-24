using FluentAssertions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using SGS.Modules.AIC.Application.Options;
using SGS.Modules.AIC.Application.Services;
using SGS.Modules.AIC.Application.Strategies;
using SGS.Modules.AIC.Application.Telemetry;
using SGS.Modules.AIC.Application.Tidal;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Calendars;
using Xunit;

namespace SGS.Modules.AIC.Tests;

internal sealed class Monitor(AiComputeOptions value) : IOptionsMonitor<AiComputeOptions>
{
    private Action<AiComputeOptions, string?>? _listener;
    public AiComputeOptions CurrentValue { get; private set; } = value;
    public AiComputeOptions Get(string? name) => CurrentValue;
    public IDisposable? OnChange(Action<AiComputeOptions, string?> listener) { _listener += listener; return null; }
    public void Set(AiComputeOptions v) { CurrentValue = v; _listener?.Invoke(v, null); }
}

public class ComputeTests
{
    // 2026-12-24（四）台灣時間 21:00
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 24, 13, 0, 0, TimeSpan.Zero));

    private static AiNodeOptions Node(int max = 1, AiNodeRole role = AiNodeRole.Inference, double vram = 0, int context = 0, params AiModelTier[] tiers) =>
        new() { BaseUrl = "http://10.0.0.1:8000/v1", Model = "m", MaxConcurrency = max, Role = role, VramGb = vram, MaxContextTokens = context, Tiers = tiers };

    private static AiComputeOptions Options(params (string Name, AiNodeOptions Node)[] nodes)
    {
        var o = new AiComputeOptions();
        foreach (var (n, v) in nodes) o.Nodes[n] = v;
        return o;
    }

    private static AiComputeOptions Tidal(AiComputeOptions o)
    {
        o.Tidal.OffPeak.Add(new AiTidalWindow { Days = AiTidalDays.Workday, Start = new(20, 0), End = new(7, 0) });
        return o;
    }

    private (AiTaskScheduler S, Monitor M) Create(AiComputeOptions o)
    {
        var m = new Monitor(o);
        return (new AiTaskScheduler(_time, m, new TidalSchedule(m, _time)), m);
    }

    private static readonly NodeSample Ok = new(0, 0, 0, null);
    private static ValueTask<IAiComputeLease?> Try(AiTaskScheduler s, AiTaskPriority p = AiTaskPriority.High, AiModelTier t = AiModelTier.Auto, int tokens = 0) =>
        s.AcquireAsync(new AiComputeRequest(p, t, tokens, TimeSpan.Zero));

    [Fact]
    public async Task 多節點並行_依節點上限並平均分散()
    {
        var (s, _) = Create(Options(("a", Node(2)), ("b", Node(2))));
        var leases = new List<IAiComputeLease?>();
        for (var i = 0; i < 5; i++) leases.Add(await Try(s));
        leases.Take(4).Select(l => l!.NodeName).Should().BeEquivalentTo("a", "a", "b", "b");
        leases[4].Should().BeNull();
        leases[0]!.Endpoint!.BaseUrl.Should().Be("http://10.0.0.1:8000/v1");
        s.GetStatus().SlotBusy.Should().BeTrue();
    }

    [Fact]
    public async Task 等級與長度決定節點_VRAM最適保留大切片()
    {
        var o = Options(("small", Node(4, vram: 10, context: 8000, tiers: [AiModelTier.Light, AiModelTier.Standard])), ("big", Node(4, vram: 40, context: 64000)));
        o.NodeSelection = NodeSelectionKeys.VramBestFit;
        var (s, _) = Create(o);
        (await Try(s, t: AiModelTier.Standard))!.NodeName.Should().Be("small");
        (await Try(s, t: AiModelTier.Flagship))!.NodeName.Should().Be("big");
        (await Try(s, t: AiModelTier.Standard, tokens: 20000))!.NodeName.Should().Be("big");
        await FluentActions.Awaiting(async () => await Try(s, t: AiModelTier.Vision)).Should().ThrowAsync<AiGatewayException>();
    }

    [Fact]
    public async Task 保留槽只供Critical()
    {
        var o = Options(("a", Node(2)));
        o.ReservedCriticalSlots = 1;
        var (s, _) = Create(o);
        (await Try(s)).Should().NotBeNull();
        (await Try(s)).Should().BeNull();
        (await Try(s, AiTaskPriority.Critical)).Should().NotBeNull();
    }

    [Fact]
    public async Task 等待過久的Low會提升到High同級()
    {
        var (s, _) = Create(new AiComputeOptions { AgingMinutes = 10 });
        var held = await s.AcquireAsync(AiTaskPriority.High);
        var low = s.AcquireAsync(AiTaskPriority.Low).AsTask();
        _time.Advance(TimeSpan.FromMinutes(11));
        var high = s.AcquireAsync(AiTaskPriority.High).AsTask();
        await held.DisposeAsync();
        await low.WaitAsync(TimeSpan.FromSeconds(5));
        high.IsCompleted.Should().BeFalse();
    }

    [Fact]
    public async Task 並行取得取消與逾時後不漏槽()
    {
        var s = new AiTaskScheduler(TimeProvider.System, new Monitor(Options(("a", Node(3)))));
        await Task.WhenAll(Enumerable.Range(0, 200).Select(async i =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(i % 7 * 5 + 1));
            try
            {
                await using var l = await s.AcquireAsync(new AiComputeRequest((AiTaskPriority)(i % 4), MaxWait: i % 2 == 0 ? TimeSpan.FromMilliseconds(i % 5 * 4) : null), i % 3 == 0 ? cts.Token : default);
                await Task.Delay(1);
            }
            catch (OperationCanceledException) { }
        })).WaitAsync(TimeSpan.FromSeconds(30));
        var status = s.GetStatus();
        status.Nodes.Single().Running.Should().Be(0);
        (status.CriticalWaiting + status.HighWaiting + status.LowWaiting + status.BatchWaiting).Should().Be(0);
        status.CurrentPriority.Should().BeNull();
    }

    [Fact]
    public async Task 節點故障_互動請求立即回報_背景等待恢復()
    {
        var (s, _) = Create(Options(("a", Node())));
        for (var i = 0; i < 3; i++) s.Report("a", null, 0);
        (await s.AcquireAsync(new AiComputeRequest(AiTaskPriority.High))).Should().BeNull();
        var low = s.AcquireAsync(AiTaskPriority.Low).AsTask();
        low.IsCompleted.Should().BeFalse();
        s.Report("a", Ok, 0);
        await low.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task 引擎指標_計入外部占用與KvCache_過期後不採用()
    {
        var (s, _) = Create(Options(("a", Node(2))));
        s.Report("a", new NodeSample(2, 0, 0.5, null), 0);
        (await Try(s)).Should().BeNull("其他執行個體已占滿");
        _time.Advance(TimeSpan.FromSeconds(61));
        s.Sweep();
        await using var l = await Try(s);
        l.Should().NotBeNull();
        s.Report("a", new NodeSample(1, 0, 0.99, null), 1);
        (await Try(s)).Should().BeNull("KV Cache 接近滿載");
    }

    [Fact]
    public async Task 外部租約_淨空_交還期限_歸還後須健康檢查()
    {
        var (s, _) = Create(Tidal(Options(("on", Node()), ("flex", Node(2, AiNodeRole.Flex)))));
        s.CreateBatchLease("on", "svc", "微調").Should().BeNull("線上節點不可出租");
        s.Report("flex", Ok, 0);
        var running = await Try(s);
        var flexRunning = await Try(s); // on 已滿，改用 flex
        flexRunning!.NodeName.Should().Be("flex");

        var lease = s.CreateBatchLease(null, "svc", "微調")!;
        lease.Phase.Should().Be(BatchLeasePhase.Draining);
        lease.YieldBy.Should().Be(new DateTimeOffset(2026, 12, 24, 22, 30, 0, TimeSpan.Zero)); // 台灣 06:30
        s.CreateBatchLease(null, "svc", "x").Should().BeNull();
        await flexRunning.DisposeAsync();
        s.HeartbeatBatchLease(lease.Id)!.Phase.Should().Be(BatchLeasePhase.Active);
        (await Try(s)).Should().BeNull("出租中不派工");

        _time.Advance(TimeSpan.FromHours(9.6));
        s.HeartbeatBatchLease(lease.Id)!.Phase.Should().Be(BatchLeasePhase.Yielding);
        s.ReleaseBatchLease(lease.Id).Should().BeTrue();
        (await Try(s)).Should().BeNull("尚未通過健康檢查");
        s.Report("flex", Ok, 0);
        (await Try(s))!.NodeName.Should().Be("flex");
        await running!.DisposeAsync();
    }

    [Fact]
    public void 外部租約_心跳逾時回收_尖峰不可出租()
    {
        var (s, _) = Create(Tidal(Options(("on", Node()), ("flex", Node(1, AiNodeRole.Flex)))));
        var lease = s.CreateBatchLease(null, "svc", "微調")!;
        _time.Advance(TimeSpan.FromSeconds(181));
        s.Sweep();
        s.HeartbeatBatchLease(lease.Id).Should().BeNull();
        s.GetStatus().Nodes.Single(n => n.Name == "flex").Available.Should().BeFalse();
        _time.Advance(TimeSpan.FromHours(12)); // 隔日 09:03
        s.CreateBatchLease(null, "svc", "微調").Should().BeNull();
    }

    [Fact]
    public async Task 組態熱更新保留執行中計數()
    {
        var (s, m) = Create(Options(("a", Node())));
        var l = await Try(s);
        m.Set(Options(("a", Node(2))));
        (await Try(s)).Should().NotBeNull();
        (await Try(s)).Should().BeNull();
        await l!.DisposeAsync();
        s.GetStatus().Nodes.Single().Running.Should().Be(1);
    }

    [Theory]
    [InlineData("2026-12-24T21:00", "2026-12-25T07:00")] // 週四晚
    [InlineData("2026-12-25T06:59", "2026-12-25T07:00")] // 跨日屬前一天
    [InlineData("2026-12-25T07:00", null)]
    [InlineData("2026-12-26T21:00", null)] // 週六不是工作日
    [InlineData("2026-12-23T21:00", null)] // 週三設為假日
    [InlineData("2026-12-20T21:00", "2026-12-21T07:00")] // 週日補班
    public void 潮汐跨日與假日(string at, string? end)
    {
        var o = Tidal(new AiComputeOptions());
        var overrides = new Dictionary<DateOnly, bool> { [new(2026, 12, 23)] = false, [new(2026, 12, 20)] = true };
        TidalRules.OffPeakUntil(DateTime.Parse(at), o.Tidal.OffPeak, d => overrides.TryGetValue(d, out var w) ? w : d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            .Should().Be(end is null ? null : DateTime.Parse(end));
    }

    [Fact]
    public void 潮汐_相鄰時段合併且採用行事曆()
    {
        var o = Tidal(new AiComputeOptions());
        o.Tidal.OffPeak.Add(new AiTidalWindow { Days = AiTidalDays.Holiday, Start = new(0, 0), End = new(0, 0) });
        var t = new TidalSchedule(new Monitor(o), _time);
        t.OffPeakUntil().Should().Be(new DateTimeOffset(2026, 12, 24, 23, 0, 0, TimeSpan.Zero));
        t.SetOverrides([new CalendarDayOverride(new(2026, 12, 25), false, "行憲紀念日")]);
        t.OffPeakUntil().Should().Be(new DateTimeOffset(2026, 12, 27, 16, 0, 0, TimeSpan.Zero)); // 週五假日＋週末，至週一 00:00
    }

    [Fact]
    public void 溢出門檻_遲滯與冷卻不抖動()
    {
        var gate = new SaturationGate(_time);
        var o = new AiPlacementOptions { EnterQueueLength = 4, ExitQueueLength = 1, CooldownSeconds = 60 };
        gate.Update(3, default, o).Should().BeFalse();
        gate.Update(4, default, o).Should().BeTrue();
        foreach (var n in new[] { 3, 1, 0, 3, 2 }) gate.Update(n, default, o).Should().BeTrue();
        _time.Advance(TimeSpan.FromSeconds(61));
        gate.Update(2, default, o).Should().BeTrue("未降到解除門檻");
        gate.Update(1, default, o).Should().BeFalse();
        gate.Update(3, default, o).Should().BeFalse();
    }

    [Theory]
    [InlineData(PlacementStrategyKeys.LocalOnly, true, true, true, false, AiTaskPriority.High, AiPlacement.Local)]
    [InlineData(PlacementStrategyKeys.LocalFirstBurst, true, true, true, false, AiTaskPriority.High, AiPlacement.Cloud)]
    [InlineData(PlacementStrategyKeys.LocalFirstBurst, false, true, true, false, AiTaskPriority.High, AiPlacement.Local)]
    [InlineData(PlacementStrategyKeys.LocalFirstBurst, true, false, false, false, AiTaskPriority.High, AiPlacement.Cloud)]
    [InlineData(PlacementStrategyKeys.LocalFirstBurst, true, true, true, false, AiTaskPriority.Batch, AiPlacement.Local)]
    [InlineData(PlacementStrategyKeys.OffPeakLocal, true, true, true, true, AiTaskPriority.High, AiPlacement.Local)]
    [InlineData(PlacementStrategyKeys.OffPeakLocal, true, true, true, false, AiTaskPriority.High, AiPlacement.Cloud)]
    public void 分流策略(string key, bool eligible, bool saturated, bool local, bool offPeak, AiTaskPriority priority, AiPlacement expected)
    {
        IComputePlacementStrategy[] all = [new LocalOnlyPlacementStrategy(), new LocalFirstBurstPlacementStrategy(), new OffPeakLocalPlacementStrategy()];
        all.Single(s => s.StrategyKey == key).Decide(new PlacementInput(new AiPlacementRequest(priority, AiModelTier.Auto, 0, eligible), saturated, local, offPeak)).Placement.Should().Be(expected);
    }

    [Fact]
    public void 解析vLLM與DCGM指標()
    {
        var s = VllmTelemetryProvider.Parse("""
            # HELP vllm:num_requests_running x
            vllm:num_requests_running{engine="0",model_name="a, \"b\"}"} 3.0
            vllm:num_requests_running{engine="1",model_name="m"} 2.0 1700000000
            vllm:num_requests_waiting{engine="0"} 1
            vllm:kv_cache_usage_perc{engine="0"} 0.25
            vllm:kv_cache_usage_perc{engine="1"} 0.5
            broken{x 1
            """);
        s.Should().Be(new NodeSample(5, 1, 0.5, null));
        VllmTelemetryProvider.Parse("vllm:gpu_cache_usage_perc 0.7").KvCacheUsage.Should().Be(0.7);

        const string dcgm = """
            DCGM_FI_DEV_FB_USED{gpu="0"} 900
            DCGM_FI_DEV_FB_FREE{gpu="0"} 100
            DCGM_FI_DEV_FB_USED{gpu="0",GPU_I_ID="1"} 30
            DCGM_FI_DEV_FB_FREE{gpu="0",GPU_I_ID="1"} 70
            """;
        DcgmReader.Parse(dcgm, "0", "1").Should().BeApproximately(0.3, 1e-9);
        DcgmReader.Parse(dcgm, "0", null).Should().BeApproximately(0.9, 1e-9);
    }

    [Fact]
    public void 組態驗證()
    {
        static bool Valid(AiComputeOptions o) => new AiComputeOptionsValidator().Validate(null, o).Succeeded;
        Valid(new AiComputeOptions()).Should().BeTrue();
        Valid(Options(("a", Node()))).Should().BeTrue();
        Valid(Options(("a", Node(role: AiNodeRole.Flex)))).Should().BeFalse("沒有線上節點");
        Valid(new AiComputeOptions { ReservedCriticalSlots = 1 }).Should().BeFalse("單槽不可全部保留");
        var pub = Options(("a", Node())); pub.Nodes["a"].BaseUrl = "https://api.example.com"; Valid(pub).Should().BeFalse();
        var gate = new AiComputeOptions(); gate.Placement.ExitQueueLength = 9; Valid(gate).Should().BeFalse();
    }
}
