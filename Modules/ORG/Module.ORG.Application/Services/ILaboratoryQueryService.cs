using SGS.Modules.ORG.Application.Reports.Dtos;
using System;
using System.Collections.Generic;
using System.Text;

namespace SGS.Modules.ORG.Application.Services
{
    public interface ILaboratoryQueryService
    {
        Task<LaboratoryListReportDto> GetReportDataAsync(string operatorName,string targetLabId, LaboratoryQueryRequest request);

        /// <summary>依條件查詢實驗室清單（目前資料來源為範例資料）。</summary>
        Task<IReadOnlyList<LaboratoryItemDto>> SearchLaboratoriesAsync(LaboratoryQueryRequest request, CancellationToken cancellationToken = default);

        /// <summary>取得某報告類別的報告清單（目前資料來源為範例資料）。</summary>
        Task<IReadOnlyList<MeReportItemDto>> GetReportsByCategoryAsync(string categoryCode, CancellationToken cancellationToken = default);

        /// <summary>依報告編號取得單筆報告（目前資料來源為範例資料）；找不到回 null。</summary>
        Task<MeReportItemDto?> GetReportAsync(string reportNo, CancellationToken cancellationToken = default);
    }
}
