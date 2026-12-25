using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using SGS.Modules.HLT.Application.Options;
using SGSFramework.Core.Health;

namespace SGS.Modules.HLT.Application.Probes;

/// <summary>磁碟剩餘空間：低於門檻降級，低於一半門檻視為失敗。</summary>
public sealed class DiskSpaceProbe(IOptions<HealthMonitorOptions> options) : IHealthProbe
{
    public string Name => "disk-space";
    public IReadOnlyCollection<string> Tags { get; } = [HealthProbeTags.Deep];

    public Task<HealthProbeResult> CheckAsync(CancellationToken cancellationToken)
    {
        var o = options.Value;
        var paths = o.DiskPaths.Length > 0 ? o.DiskPaths : [AppContext.BaseDirectory];
        var worst = HealthProbeStatus.Healthy;
        var notes = new List<string>();

        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (path.StartsWith(@"\\", StringComparison.Ordinal))
            {
                if (!Directory.Exists(path)) { worst = HealthProbeStatus.Unhealthy; notes.Add($"{path} 無法存取"); }
                continue;
            }

            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) continue;
            var drive = new DriveInfo(root);
            if (!drive.IsReady) { worst = HealthProbeStatus.Unhealthy; notes.Add($"{root} 未就緒"); continue; }

            var freePct = (double)drive.AvailableFreeSpace / drive.TotalSize * 100;
            if (freePct < o.MinFreeDiskPercent / 2.0) { worst = HealthProbeStatus.Unhealthy; notes.Add($"{root} 剩餘 {freePct:F1}%"); }
            else if (freePct < o.MinFreeDiskPercent)
            {
                if (worst == HealthProbeStatus.Healthy) worst = HealthProbeStatus.Degraded;
                notes.Add($"{root} 剩餘 {freePct:F1}%");
            }
        }

        return Task.FromResult(new HealthProbeResult(worst, notes.Count == 0 ? null : string.Join("；", notes)));
    }
}

/// <summary>執行緒集區飢餓與行程記憶體。</summary>
public sealed class ResourceProbe(IOptions<HealthMonitorOptions> options) : IHealthProbe
{
    public string Name => "resources";
    public IReadOnlyCollection<string> Tags { get; } = [HealthProbeTags.Deep];
    public bool FailureIsDegraded => true;

    public Task<HealthProbeResult> CheckAsync(CancellationToken cancellationToken)
    {
        ThreadPool.GetMaxThreads(out var maxWorker, out _);
        ThreadPool.GetAvailableThreads(out var availWorker, out _);
        var notes = new List<string>();

        if (maxWorker > 0 && availWorker < maxWorker * 0.1)
            notes.Add($"執行緒集區可用 {availWorker}/{maxWorker}");

        var limitMb = options.Value.MaxWorkingSetMb;
        if (limitMb > 0)
        {
            using var process = Process.GetCurrentProcess();
            var mb = process.WorkingSet64 / 1024 / 1024;
            if (mb > limitMb) notes.Add($"工作集 {mb} MB 超過 {limitMb} MB");
        }

        return Task.FromResult(notes.Count == 0
            ? HealthProbeResult.Healthy()
            : HealthProbeResult.Degraded(string.Join("；", notes)));
    }
}

/// <summary>外部 HTTP 相依（例如 HMS、Ollama、Whisper）：能連上且非 5xx 即視為可達。</summary>
public sealed class HttpDependencyProbe(HttpDependencyTarget target, IHttpClientFactory clientFactory) : IHealthProbe
{
    public string Name => $"http-{target.Name}";
    public IReadOnlyCollection<string> Tags { get; } = [HealthProbeTags.Deep];
    public bool FailureIsDegraded => !target.Critical;

    public async Task<HealthProbeResult> CheckAsync(CancellationToken cancellationToken)
    {
        var client = clientFactory.CreateClient();
        using var response = await client.GetAsync(target.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        return (int)response.StatusCode < 500
            ? HealthProbeResult.Healthy()
            : HealthProbeResult.Unhealthy($"HTTP {(int)response.StatusCode}");
    }
}

/// <summary>SMTP 主機 TCP 連線（不寄信、不認證）。未設定主機時略過。</summary>
public sealed class SmtpProbe(IConfiguration config) : IHealthProbe
{
    public string Name => "smtp";
    public IReadOnlyCollection<string> Tags { get; } = [HealthProbeTags.Deep];
    public bool FailureIsDegraded => true;

    public async Task<HealthProbeResult> CheckAsync(CancellationToken cancellationToken)
    {
        var host = config["AlertSettings:Smtp:Host"];
        if (string.IsNullOrWhiteSpace(host)) return HealthProbeResult.Healthy("未設定，略過");
        var port = config.GetValue("AlertSettings:Smtp:Port", 25);

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
        return HealthProbeResult.Healthy();
    }
}
