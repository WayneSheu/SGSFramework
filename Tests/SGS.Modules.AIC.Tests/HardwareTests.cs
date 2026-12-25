using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using SGS.Modules.AIC.Application.Options;
using SGS.Modules.AIC.Application.Services;
using SGS.Modules.AIC.Application.Telemetry;
using SGS.Modules.AIC.Application.Tidal;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Health;
using Xunit;

namespace SGS.Modules.AIC.Tests;

public class HardwareTests
{
    private const string Url = "http://gpu01:9400/metrics";
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 25, 2, 0, 0, TimeSpan.Zero));

    private sealed class Http(Func<string, string?> body) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(body(request.RequestUri?.ToString() ?? string.Empty) is { } t
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(t) }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    private static AiNodeOptions Node(AiNodeRole role = AiNodeRole.Inference, string? gpu = null) =>
        new() { BaseUrl = "http://10.0.0.1:8000/v1", Model = "m", Role = role, DcgmMetricsUrl = Url, DcgmGpu = gpu };

    private (HardwareMonitor M, MetricHistory H) Create(AiComputeOptions o, Func<string, string?>? body = null)
    {
        var history = new MetricHistory(_time);
        return (new HardwareMonitor(new NodeHttpReader(new Http(body ?? (_ => null))), history, new Monitor(o), _time, NullLogger<HardwareMonitor>.Instance), history);
    }

    private static string Gpu(double temp, double throttle = 0, double util = 0.5, string gpu = "0", string extra = "") => $$"""
        DCGM_FI_DEV_GPU_UTIL_RATIO{gpu="{{gpu}}",modelName="NVIDIA A100"} {{util}}
        DCGM_FI_DEV_GPU_TEMP_CELSIUS{gpu="{{gpu}}"} {{temp}}
        DCGM_FI_DEV_GPU_TEMP_SLOWDOWN_CELSIUS{gpu="{{gpu}}"} 90
        DCGM_FI_DEV_BOARD_POWER_WATTS{gpu="{{gpu}}"} 250
        DCGM_FI_DEV_GPU_THERMAL_THROTTLE_SECONDS_TOTAL{gpu="{{gpu}}"} {{throttle}}
        {{extra}}

        """;

    [Fact]
    public void 新舊版指標換算成相同單位()
    {
        var current = DcgmGpuParser.Parse("""
            DCGM_FI_DEV_GPU_UTIL_RATIO{gpu="0",modelName="A100"} 0.75
            DCGM_FI_DEV_FB_CAPACITY_BYTES{gpu="0"} 1073741824
            DCGM_FI_DEV_FB_USED_BYTES{gpu="0"} 536870912
            DCGM_FI_DEV_FAN_SPEED_RATIO{gpu="0"} 0.4
            DCGM_FI_DEV_GPU_TEMP_CELSIUS{gpu="0"} 61
            DCGM_FI_DEV_BOARD_POWER_WATTS{gpu="0"} 200
            DCGM_FI_DEV_BOARD_POWER_LIMIT_ENFORCED_WATTS{gpu="0"} 400
            DCGM_FI_DEV_NVLINK_THROUGHPUT_BYTES_PER_SECOND{gpu="0"} 1000
            """).Single();
        var legacy = DcgmGpuParser.Parse("""
            DCGM_FI_DEV_GPU_UTIL{gpu="0",modelName="A100"} 75
            DCGM_FI_DEV_FB_FREE{gpu="0"} 512
            DCGM_FI_DEV_FB_USED{gpu="0"} 512
            DCGM_FI_DEV_FAN_SPEED{gpu="0"} 40
            DCGM_FI_DEV_GPU_TEMP{gpu="0"} 61
            DCGM_FI_DEV_POWER_USAGE{gpu="0"} 200
            DCGM_FI_DEV_ENFORCED_POWER_LIMIT{gpu="0"} 400
            DCGM_FI_DEV_NVLINK_BANDWIDTH_TOTAL{gpu="0"} 1000
            """).Single();
        current.NvlinkBytesPerSecond.Should().Be(1000);
        legacy.NvlinkBytesPerSecond.Should().BeNull("舊版單位未載明");
        legacy.Should().BeEquivalentTo(current, o => o.Excluding(g => g.NvlinkBytesPerSecond));
        current.MemoryTotalBytes.Should().Be(1073741824);
    }

    [Fact]
    public void 缺少的指標為null而非零_GPU依編號排序()
    {
        var gpus = DcgmGpuParser.Parse("DCGM_FI_DEV_GPU_TEMP{gpu=\"10\"} 50\nDCGM_FI_DEV_GPU_TEMP{gpu=\"2\"} 51\nDCGM_FI_DEV_GPU_TEMP 9");
        gpus.Select(g => g.Gpu).Should().Equal("2", "10");
        gpus[0].Should().BeEquivalentTo(new { Utilization = (double?)null, FanRatio = (double?)null, PowerWatts = (double?)null, MemoryTotalBytes = (double?)null, NvlinkBytesPerSecond = (double?)null });
    }

    [Fact]
    public void MIG切片_記憶體加總_使用率不加總_溫度取整卡()
    {
        var g = DcgmGpuParser.Parse("""
            DCGM_FI_PROF_GR_ENGINE_UTIL_RATIO{gpu="0",GPU_I_ID="1",GPU_I_PROFILE="3g.40gb"} 0.9
            DCGM_FI_PROF_GR_ENGINE_UTIL_RATIO{gpu="0",GPU_I_ID="2",GPU_I_PROFILE="3g.40gb"} 0.1
            DCGM_FI_DEV_FB_USED_BYTES{gpu="0",GPU_I_ID="1"} 30
            DCGM_FI_DEV_FB_FREE_BYTES{gpu="0",GPU_I_ID="1"} 10
            DCGM_FI_DEV_FB_USED_BYTES{gpu="0",GPU_I_ID="2"} 5
            DCGM_FI_DEV_FB_FREE_BYTES{gpu="0",GPU_I_ID="2"} 35
            DCGM_FI_DEV_GPU_TEMP_CELSIUS{gpu="0",GPU_I_ID="1"} 70
            """).Single();
        (g.Utilization, g.MemoryUsedBytes, g.MemoryTotalBytes, g.TemperatureC).Should().Be((null, 35, 80, 70));
        g.Slices.Should().HaveCount(2);
        g.Slices[0].Should().Be(new GpuSlice("1", "3g.40gb", 0.9, 30, 40));
    }

    [Fact]
    public async Task 過熱判斷_降頻持續示警_中斷後不顯示舊值()
    {
        var o = new AiComputeOptions();
        o.Hosts["gpu01"] = new AiHostOptions { DcgmMetricsUrl = Url, Rack = "A1" };
        var text = Gpu(60);
        var (m, _) = Create(o, _ => text);
        var probe = new HardwareHealthProbe(m);
        async Task<ThermalState> Sample(string? next)
        {
            text = next;
            _time.Advance(TimeSpan.FromSeconds(10));
            await m.SampleAsync(default);
            return m.GetOverview().Hosts.Single().Gpus.Single().Thermal;
        }

        (await Sample(Gpu(60, 5))).Should().Be(ThermalState.Normal, "第一次讀到的累計值只是基準");
        (await Sample(Gpu(80, 5))).Should().Be(ThermalState.Warning);
        (await probe.CheckAsync(default)).Status.Should().Be(HealthProbeResult.Healthy(string.Empty).Status);
        (await Sample(Gpu(90, 5))).Should().Be(ThermalState.Critical);
        (await probe.CheckAsync(default)).Status.Should().Be(HealthProbeResult.Degraded(string.Empty).Status);
        (await Sample(Gpu(70, 6))).Should().Be(ThermalState.Critical, "剛發生過熱降頻");
        _time.Advance(TimeSpan.FromMinutes(11));
        (await Sample(Gpu(70, 0))).Should().Be(ThermalState.Normal, "計數器歸零不算降頻");

        text = null;
        _time.Advance(TimeSpan.FromSeconds(61));
        await m.SampleAsync(default);
        var host = m.GetOverview().Hosts.Single();
        (host.Online, host.Gpus.Count).Should().Be((false, 0));
        (await probe.CheckAsync(default)).Status.Should().Be(HealthProbeResult.Degraded(string.Empty).Status);
    }

    [Fact]
    public void 沒有降頻溫度_不判斷過熱_可由組態補上()
    {
        const string text = "DCGM_FI_DEV_GPU_TEMP{gpu=\"0\"} 95";
        var o = new AiComputeOptions();
        o.Hosts["h"] = new AiHostOptions { DcgmMetricsUrl = Url };
        var (m, _) = Create(o);
        m.Report("h", o.Hosts["h"], text, null);
        m.GetOverview().Hosts.Single().Gpus.Single().Thermal.Should().Be(ThermalState.Unknown);
        o.Hosts["h"].SlowdownTemperatureC = 90;
        m.GetOverview().Hosts.Single().Gpus.Single().Thermal.Should().Be(ThermalState.Critical);
    }

    [Fact]
    public void 機櫃功耗合計_缺少上限時不顯示上限()
    {
        var o = new AiComputeOptions();
        o.Hosts["a"] = new AiHostOptions { DcgmMetricsUrl = "http://a:9400/metrics", Rack = "A1" };
        o.Hosts["b"] = new AiHostOptions { DcgmMetricsUrl = "http://b:9400/metrics", Rack = "A1" };
        var (m, _) = Create(o);
        const string limit = "DCGM_FI_DEV_BOARD_POWER_LIMIT_ENFORCED_WATTS{gpu=\"0\"} 400";
        m.Report("a", o.Hosts["a"], Gpu(60, extra: limit), null);
        m.GetOverview().Racks.Single().Should().Be(new RackPower("A1", 1, 1, 1, 250, 400), "b 尚未回報");
        m.Report("b", o.Hosts["b"], Gpu(60), null);
        m.GetOverview().Racks.Single().Should().Be(new RackPower("A1", 0, 2, 2, 500, null));
    }

    [Fact]
    public void InfiniBand由累計值換算速率_歸零時不顯示負值()
    {
        var o = new AiComputeOptions();
        o.Hosts["h"] = new AiHostOptions { NodeExporterMetricsUrl = "http://h:9100/metrics" };
        var (m, _) = Create(o);
        static string Ib(double tx, double rx) => $$"""
            node_infiniband_port_data_transmitted_bytes_total{device="mlx5_0",port="1"} {{tx}}
            node_infiniband_port_data_received_bytes_total{device="mlx5_0",port="1"} {{rx}}
            node_infiniband_rate_bytes_per_second{device="mlx5_0",port="1"} 2.5e+10
            """;
        InfinibandStatus? Next(double tx, double rx)
        {
            m.Report("h", o.Hosts["h"], null, Ib(tx, rx));
            var s = m.GetOverview().Hosts.Single().Infiniband;
            _time.Advance(TimeSpan.FromSeconds(10));
            return s;
        }
        Next(1000, 1000).Should().Be(new InfinibandStatus(1, null, null, 2.5e10));
        Next(2000, 5000).Should().Be(new InfinibandStatus(1, 100, 400, 2.5e10));
        Next(0, 6000).Should().Be(new InfinibandStatus(1, null, 100, 2.5e10));
        InfinibandCounters.Parse("node_load1 1").Should().BeNull();
    }

    [Fact]
    public void 只設定節點DCGM_以節點名稱顯示主機且多卡對應()
    {
        var o = new AiComputeOptions();
        o.Nodes["n1"] = Node(gpu: "0,1");
        o.Nodes["n2"] = Node(gpu: "2");
        var (m, _) = Create(o);
        m.Report("n1", new AiHostOptions { DcgmMetricsUrl = Url }, Gpu(60, util: 0.2) + Gpu(60, util: 0.6, gpu: "1") + Gpu(60, util: 0.01, gpu: "2"), null);
        var host = m.GetOverview().Hosts.Single();
        host.Name.Should().Be("n1");
        host.Gpus.Select(g => g.Nodes.Single()).Should().Equal("n1", "n1", "n2");
        m.UtilizationOf(o.Nodes["n1"]).Should().Be(0.6);
        m.UtilizationOf(o.Nodes["n2"]).Should().Be(0.01);
        _time.Advance(TimeSpan.FromSeconds(61));
        m.UtilizationOf(o.Nodes["n1"]).Should().BeNull("指標已過期");
    }

    [Fact]
    public void 歷史_分鐘彙總_合併時段_保留二十四小時()
    {
        var h = new MetricHistory(_time);
        h.Add("k", 1, null);
        h.Add("k", 3, null);
        h.Get("k", TimeSpan.FromHours(1)).Single().Should().BeEquivalentTo(new { Average = new double?[] { 2, null }, Max = new double?[] { 3, null } });
        for (var i = 0; i < 1500; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(1));
            h.Add("k", 10, null);
        }
        h.Get("k", TimeSpan.FromHours(24)).Count.Should().BeLessThanOrEqualTo(MetricHistory.MaxPoints + 1);
        h.Summarize("k", 0, TimeSpan.FromHours(48)).Average.Should().Be(10, "超過 24 小時的樣本已移除");
        _time.Advance(TimeSpan.FromHours(25));
        h.Trim();
        h.Summarize("k", 0, TimeSpan.FromHours(48)).Count.Should().Be(0);
    }

    [Fact]
    public async Task 任務清單與執行時間_會議暫停背景作業()
    {
        var s = new AiTaskScheduler(_time);
        var run = await s.AcquireAsync(new AiComputeRequest(AiTaskPriority.High) { Module = "REQ", Workload = "req.diagram" });
        var low = s.AcquireAsync(new AiComputeRequest(AiTaskPriority.Low) { Module = "MTG" }).AsTask();
        s.MarkMeetingActive("m");
        _time.Advance(TimeSpan.FromSeconds(30));
        var t = s.GetTasks();
        t.Running.Single().Should().BeEquivalentTo(new { Module = "REQ", Workload = "req.diagram", NodeName = "local", StartedAtUtc = _time.GetUtcNow().AddSeconds(-30) });
        t.Waiting.Single().Should().BeEquivalentTo(new { Module = "MTG", NodeName = (string?)null, PausedByMeeting = true });
        await run!.DisposeAsync();
        s.ClearMeetingActive(null);
        await (await low)!.DisposeAsync();
        t = s.GetTasks();
        (t.RunningCount, t.WaitingCount, t.RunSeconds.Count, t.RunSeconds.Max, t.WaitSeconds.Max).Should().Be((0, 0, 2, 30, 30));
    }

    [Fact]
    public async Task 閒置率_短工作不漏記_GPU忙碌不算閒置_停止派工不計入()
    {
        var o = new AiComputeOptions();
        o.Nodes["a"] = Node();
        var s = new AiTaskScheduler(_time, new Monitor(o));
        double? gpu = null;
        s.SampleActivity(_ => gpu);
        await (await s.AcquireAsync(new AiComputeRequest(AiTaskPriority.High)))!.DisposeAsync();
        s.SampleActivity(_ => gpu); // 兩次取樣之間完成的工作
        s.GetIdleRates().Single().Should().Be(new NodeIdle("a", 0.5, 0.5, false));
        gpu = 0.8;
        s.SampleActivity(_ => gpu);
        gpu = 0.01;
        s.SampleActivity(_ => gpu);
        s.SetDrained("a", true);
        s.SampleActivity(_ => gpu);
        s.GetIdleRates().Single().Should().Be(new NodeIdle("a", 0.5, 0.5, true));
    }

    [Fact]
    public void 訓練排隊_先到先得_輪到時沿用識別碼_逾時移除()
    {
        var o = new AiComputeOptions();
        o.Nodes["on"] = Node();
        o.Nodes["batch"] = Node(AiNodeRole.Batch);
        var s = new AiTaskScheduler(_time, new Monitor(o), new TidalSchedule(new Monitor(o), _time));
        var first = s.CreateBatchLease(null, "svc", "a")!;
        s.CreateBatchLease(null, "svc", "b").Should().BeNull("未要求等候時維持原行為");
        s.CreateBatchLease("on", "svc", "b", wait: true).Should().BeNull("線上節點永遠不可出租");
        var q1 = s.CreateBatchLease(null, "svc", "微調", BatchLeaseKind.Training, wait: true)!;
        var q2 = s.CreateBatchLease(null, "svc", "c", wait: true)!;
        q1.Should().BeEquivalentTo(new { Phase = BatchLeasePhase.Queued, NodeName = (string?)null, Kind = BatchLeaseKind.Training });
        s.GetBatchLeases().Select(l => l.Id).Should().Equal(first.Id, q1.Id, q2.Id);

        s.ReleaseBatchLease(first.Id).Should().BeTrue();
        s.CreateBatchLease(null, "svc", "插隊").Should().BeNull();
        s.HeartbeatBatchLease(q2.Id)!.Phase.Should().Be(BatchLeasePhase.Queued);
        s.HeartbeatBatchLease(q1.Id).Should().BeEquivalentTo(new { q1.Id, Phase = BatchLeasePhase.Active, NodeName = "batch", q1.CreatedAtUtc });

        _time.Advance(TimeSpan.FromSeconds(120));
        s.HeartbeatBatchLease(q1.Id).Should().NotBeNull();
        _time.Advance(TimeSpan.FromSeconds(120));
        s.Sweep();
        s.HeartbeatBatchLease(q2.Id).Should().BeNull();
        s.GetBatchLeases().Single().Id.Should().Be(q1.Id);
    }

    [Fact]
    public void 組態驗證_主機()
    {
        static bool Valid(AiHostOptions h)
        {
            var o = new AiComputeOptions();
            o.Hosts["h"] = h;
            return new AiComputeOptionsValidator().Validate(null, o).Succeeded;
        }
        Valid(new AiHostOptions { DcgmMetricsUrl = Url }).Should().BeTrue();
        Valid(new AiHostOptions()).Should().BeFalse();
        Valid(new AiHostOptions { DcgmMetricsUrl = "https://metrics.example.com/metrics" }).Should().BeFalse();
        Valid(new AiHostOptions { NodeExporterMetricsUrl = Url, SlowdownTemperatureC = 5 }).Should().BeFalse();
    }

    private const string Arc = "luid=\"0x00000000_0x00011385\",device_id=\"PCI\\\\VEN_8086&DEV_B080\\\\3&1\"";
    private const string Npu = "luid=\"0x00000000_0x0001182F\",device_id=\"PCI\\\\VEN_8086&DEV_B03E\\\\3&1\"";
    private const double Gb = 1024d * 1024 * 1024;

    private static string Engine(string adapter, int pid, int eng, string type, double value) =>
        $"windows_gpu_engine_time_seconds_total{{process_id=\"{pid}\",{adapter},phys=\"0\",eng=\"{eng}\",engtype=\"{type}\"}} {value}\n";

    private static string ArcText(double dedicatedGb = 0.125) =>
        $"windows_gpu_info{{{Arc},name=\"Intel(R) Arc(TM) B390 GPU\"}} 1\nwindows_gpu_dedicated_video_memory_size_bytes{{{Arc}}} {dedicatedGb * Gb}\n" +
        $"windows_gpu_shared_system_memory_size_bytes{{{Arc}}} {18 * Gb}\nwindows_gpu_adapter_memory_dedicated_bytes{{{Arc},phys=\"0\"}} {0.5 * Gb}\n" +
        $"windows_gpu_adapter_memory_shared_bytes{{{Arc},phys=\"0\"}} {10 * Gb}\n";

    [Fact]
    public void Windows_使用率取最忙碌引擎_第一次為null_新程序與重設不高估()
    {
        var s = new WindowsGpuSampler();
        var t = _time.GetUtcNow();
        s.Read(ArcText() + Engine(Arc, 1, 0, "3D", 100) + Engine(Arc, 1, 1, "Compute", 50) + Engine(Arc, 2, 1, "Compute", 20) + Engine(Arc, 9, 0, "3D", 500), t)
            .Single().Utilization.Should().BeNull();

        var g = s.Read(ArcText() + Engine(Arc, 1, 0, "3D", 101) + Engine(Arc, 1, 1, "Compute", 54) + Engine(Arc, 2, 1, "Compute", 22)
            + Engine(Arc, 9, 0, "3D", 1) + Engine(Arc, 77, 0, "3D", 300), t.AddSeconds(10)).Single();
        g.Utilization.Should().BeApproximately(0.6, 1e-9, "Compute 引擎兩個程序合計 6 秒／10 秒");
        g.Model.Should().Be("Intel(R) Arc(TM) B390 GPU");
        g.TemperatureC.Should().BeNull();
        g.PowerWatts.Should().BeNull();

        s.Read(ArcText() + Engine(Arc, 1, 1, "Compute", 54), t.AddSeconds(20)).Single().Utilization.Should().Be(0);
        // 驅動程式偶爾回報不可能的忙碌時間：只捨棄該筆，其他引擎照常計算
        s.Read(ArcText() + Engine(Arc, 1, 1, "Compute", 59) + Engine(Arc, 3, 2, "VideoDecode", 0), t.AddSeconds(30)).Single().Utilization.Should().BeApproximately(0.5, 1e-9);
        s.Read(ArcText() + Engine(Arc, 1, 1, "Compute", 62) + Engine(Arc, 3, 2, "VideoDecode", 85), t.AddSeconds(40)).Single().Utilization.Should().BeApproximately(0.3, 1e-9);
        s.Read(ArcText() + Engine(Arc, 1, 1, "Compute", 73), t.AddSeconds(50)).Single().Utilization.Should().Be(1, "取樣誤差內以 100% 為上限");
    }

    [Fact]
    public void Windows_內建顯示晶片用共用記憶體_獨立顯示卡用專用記憶體()
    {
        var integrated = new WindowsGpuSampler().Read(ArcText(), _time.GetUtcNow()).Single();
        integrated.MemoryShared.Should().BeTrue();
        integrated.MemoryUsedBytes.Should().Be(10.5 * Gb);
        integrated.MemoryTotalBytes.Should().Be(18.125 * Gb);

        var discrete = new WindowsGpuSampler().Read(ArcText(dedicatedGb: 16), _time.GetUtcNow()).Single();
        discrete.MemoryShared.Should().BeFalse();
        discrete.MemoryUsedBytes.Should().Be(0.5 * Gb);
        discrete.MemoryTotalBytes.Should().Be(16 * Gb);
    }

    [Fact]
    public void Windows_排除NPU_並顯示於總覽且不判斷過熱()
    {
        var text = ArcText() + Engine(Arc, 1, 0, "3D", 1) + $"windows_gpu_info{{{Npu},name=\"Intel(R) AI Boost\"}} 1\n" + Engine(Npu, 0, 0, "Neural", 5);
        var o = new AiComputeOptions { Hosts = { ["dev01"] = new AiHostOptions { WindowsExporterMetricsUrl = "http://localhost:9182/metrics" } } };
        var (m, h) = Create(o);
        m.Report("dev01", o.Hosts["dev01"], null, null, text);
        _time.Advance(TimeSpan.FromSeconds(10));
        m.Report("dev01", o.Hosts["dev01"], null, null, text);

        var host = m.GetOverview().Hosts.Single();
        host.Online.Should().BeTrue();
        var gpu = host.Gpus.Single();
        gpu.Id.Should().Be("dev01/0");
        gpu.Thermal.Should().Be(ThermalState.Unknown);
        gpu.MemoryShared.Should().BeTrue();
        gpu.Utilization.Should().Be(0);
        h.Should().NotBeNull();
    }

    [Fact]
    public void 主機不可同時設定兩種GPU來源()
    {
        var v = new AiComputeOptionsValidator();
        ValidateOptionsResult Check(string? dcgm, string? windows) =>
            v.Validate(null, new AiComputeOptions { Hosts = { ["h"] = new AiHostOptions { DcgmMetricsUrl = dcgm, WindowsExporterMetricsUrl = windows } } });
        Check(null, "http://localhost:9182/metrics").Succeeded.Should().BeTrue();
        Check(Url, "http://localhost:9182/metrics").FailureMessage.Should().Contain("只能擇一");
        Check(null, "https://example.com/metrics").FailureMessage.Should().Contain("內網");
    }
}
