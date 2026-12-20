using Microsoft.Extensions.Logging;
using SGSFramework.Core.Abstractions.Adapters;

namespace SGSFramework.AuthTokenBucket.Services;

/// <summary>
/// 實驗室元數據提供者之後援實作：當 ORG 外掛模組未載入（plugins 目錄缺少模組 DLL）時，
/// 確保框架 DI 容器驗證仍能通過。一律回傳 null 元數據（fail-closed），
/// 實驗室類別授權與端點存取規則將拒絕存取，避免權限繞過。
/// </summary>
public sealed class UnconfiguredLaboratoryMetadataProvider(
    ILogger<UnconfiguredLaboratoryMetadataProvider> logger) : ILaboratoryMetadataProvider
{
    public Task<LaboratoryMetadataDto?> GetLaboratoryMetadataAsync(int labId, CancellationToken cancellationToken = default)
    {
        logger.LogWarning(
            "ORG 模組未載入，實驗室元數據不可用（LabId: {LabId}）。實驗室授權將以 fail-closed 拒絕。",
            labId);
        return Task.FromResult<LaboratoryMetadataDto?>(null);
    }

    public Task<LaboratoryMetadataDto?> GetLaboratoryMetadataAsync(Guid tenantLabId, CancellationToken cancellationToken = default)
    {
        logger.LogWarning(
            "ORG 模組未載入，實驗室元數據不可用（TenantLabId: {TenantLabId}）。實驗室授權將以 fail-closed 拒絕。",
            tenantLabId);
        return Task.FromResult<LaboratoryMetadataDto?>(null);
    }
}