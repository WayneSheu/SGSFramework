using SGSFramework.CodeSecurity.Abstractions;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SGSFramework.CodeSecurity.Services.Signings
{
    public class AzureKeyVaultSigner : ISigningService
    {
        private const string DefaultTimestampUrl = "https://timestamp.digicert.com";
        private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".dll",
            ".exe"
        };

        private readonly string _signtoolPath = @"C:\Program Files (x86)\Windows Kits\10\bin\x64\signtool.exe";

        public async Task<SigningResult> SignArtifactAsync(string artifactPath, string? timestampUrl = DefaultTimestampUrl, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(artifactPath))
            {
                return SigningResult.CreateFailure(string.Empty, "Artifact path is required.");
            }

            string fullArtifactPath;
            try
            {
                fullArtifactPath = Path.GetFullPath(artifactPath);
            }
            catch (Exception)
            {
                return SigningResult.CreateFailure(artifactPath, "Invalid artifact path.");
            }

            if (!File.Exists(fullArtifactPath))
            {
                return SigningResult.CreateFailure(artifactPath, "Artifact file not found.");
            }

            var extension = Path.GetExtension(fullArtifactPath);
            if (!AllowedExtensions.Contains(extension))
            {
                return SigningResult.CreateFailure(artifactPath, "Unsupported artifact file extension.");
            }

            var effectiveTimestampUrl = string.IsNullOrWhiteSpace(timestampUrl) ? DefaultTimestampUrl : timestampUrl.Trim();
            if (!Uri.TryCreate(effectiveTimestampUrl, UriKind.Absolute, out var timestampUri) ||
                !string.Equals(timestampUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return SigningResult.CreateFailure(artifactPath, "Timestamp URL must be a valid HTTPS URL.");
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = _signtoolPath,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                // 使用 ArgumentList 逐項傳參，避免命令列引號逃逸與參數注入
                startInfo.ArgumentList.Add("sign");
                startInfo.ArgumentList.Add("/tr");
                startInfo.ArgumentList.Add(timestampUri.AbsoluteUri);
                startInfo.ArgumentList.Add("/td");
                startInfo.ArgumentList.Add("sha256");
                startInfo.ArgumentList.Add("/fd");
                startInfo.ArgumentList.Add("sha256");
                startInfo.ArgumentList.Add("/a");
                startInfo.ArgumentList.Add(fullArtifactPath);

                using var process = Process.Start(startInfo);
                if (process is null)
                {
                    return SigningResult.CreateFailure(artifactPath, "Failed to start signing tool process.");
                }

                await process.WaitForExitAsync(ct).ConfigureAwait(false);

                if (process.ExitCode == 0)
                {
                    return SigningResult.CreateSuccess(artifactPath, "SIGNED_BY_AKV");
                }

                // 不直接將 stderr 原始內容對外暴露，僅回傳 exit code 供追蹤
                return SigningResult.CreateFailure(artifactPath, $"SignTool failed with exit code {process.ExitCode}.");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // 去敏：不對外揭露內部系統例外訊息與本機路徑細節
                return SigningResult.CreateFailure(artifactPath, "Artifact signing execution failed.");
            }
        }
    }
}
