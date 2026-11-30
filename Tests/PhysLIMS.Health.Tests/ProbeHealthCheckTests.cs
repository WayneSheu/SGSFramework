using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using PhysLIMS.API.Health;
using SGSFramework.Core.Health;

namespace PhysLIMS.Health.Tests;

public class ProbeHealthCheckTests
{
    private sealed class FakeProbe(string name, string tag, Func<CancellationToken, Task<HealthProbeResult>> run,
        bool degraded = false) : IHealthProbe
    {
        public int Calls;
        public string Name => name;
        public IReadOnlyCollection<string> Tags { get; } = [tag];
        public bool FailureIsDegraded => degraded;
        public Task<HealthProbeResult> CheckAsync(CancellationToken ct) { Interlocked.Increment(ref Calls); return run(ct); }
    }

    private static (ProbeHealthCheck Check, FakeTimeProvider Time) Create(HealthOptions opt, params IHealthProbe[] probes)
    {
        var sc = new ServiceCollection();
        foreach (var p in probes) sc.AddSingleton(p);
        sc.AddSingleton<IEnumerable<IHealthProbe>>(probes);
        var sp = sc.BuildServiceProvider();
        var time = new FakeTimeProvider();
        return (new ProbeHealthCheck(sp, HealthProbeTags.Ready, time, Options.Create(opt),
            NullLogger<ProbeHealthCheck>.Instance), time);
    }

    private static Task<HealthProbeResult> Ok(CancellationToken _) => Task.FromResult(HealthProbeResult.Healthy());

    [Fact]
    public async Task 全部健康_回傳Healthy()
    {
        var (c, _) = Create(new HealthOptions { CacheSeconds = 0 }, new FakeProbe("a", "ready", Ok));
        (await c.CheckHealthAsync(new HealthCheckContext())).Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact]
    public async Task 探針拋例外_視為Unhealthy_不外洩()
    {
        var (c, _) = Create(new HealthOptions { CacheSeconds = 0 },
            new FakeProbe("a", "ready", _ => throw new InvalidOperationException("secret conn string")));
        var r = await c.CheckHealthAsync(new HealthCheckContext());
        r.Status.Should().Be(HealthStatus.Unhealthy);
        r.Description.Should().BeNull();
        r.Data.Values.Should().NotContain(v => v.ToString()!.Contains("secret"));
    }

    [Fact]
    public async Task 非關鍵探針失敗_僅降級()
    {
        var (c, _) = Create(new HealthOptions { CacheSeconds = 0 },
            new FakeProbe("a", "ready", Ok),
            new FakeProbe("log", "ready", _ => throw new Exception("x"), degraded: true));
        (await c.CheckHealthAsync(new HealthCheckContext())).Status.Should().Be(HealthStatus.Degraded);
    }

    [Fact]
    public async Task 探針逾時_視為失敗()
    {
        var (c, _) = Create(new HealthOptions { CacheSeconds = 0, ProbeTimeoutSeconds = 1 },
            new FakeProbe("slow", "ready", async ct => { await Task.Delay(Timeout.Infinite, ct); return HealthProbeResult.Healthy(); }));
        (await c.CheckHealthAsync(new HealthCheckContext())).Status.Should().Be(HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task 快取期間不重複執行_過期後重新執行()
    {
        var p = new FakeProbe("a", "ready", Ok);
        var (c, time) = Create(new HealthOptions { CacheSeconds = 5 }, p);
        await c.CheckHealthAsync(new HealthCheckContext());
        await c.CheckHealthAsync(new HealthCheckContext());
        p.Calls.Should().Be(1);
        time.Advance(TimeSpan.FromSeconds(6));
        await c.CheckHealthAsync(new HealthCheckContext());
        p.Calls.Should().Be(2);
    }

    [Fact]
    public async Task 停用探針與其他標籤_不執行()
    {
        var off = new FakeProbe("off", "ready", Ok);
        var other = new FakeProbe("deep", "deep", Ok);
        var (c, _) = Create(new HealthOptions { CacheSeconds = 0, DisabledProbes = ["off"] }, off, other);
        await c.CheckHealthAsync(new HealthCheckContext());
        off.Calls.Should().Be(0);
        other.Calls.Should().Be(0);
    }
}

/// <summary>最小可控時間來源，避免額外 NuGet 相依。</summary>
internal sealed class FakeTimeProvider : TimeProvider
{
    private DateTimeOffset _now = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}
