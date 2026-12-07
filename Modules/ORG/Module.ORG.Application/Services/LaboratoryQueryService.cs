using SGS.Modules.ORG.Application.Reports.Dtos;
using SGS.Modules.ORG.Application.Reports.Samples;
using System;
using System.Collections.Generic;
using System.Text;

namespace SGS.Modules.ORG.Application.Services
{
    /// <summary>
    /// ME 實驗室報表查詢服務。<b>目前資料來源為 <see cref="MELaboratorySampleData"/> 範例資料</b>
    /// （原本查 ORG 組織表，但類別與負責人欄位不存在，PDF 會是空白欄位）；日後改為真實資料時替換這裡即可。
    /// </summary>
    public class LaboratoryQueryService : ILaboratoryQueryService
    {
        public Task<LaboratoryListReportDto> GetReportDataAsync(string operatorName, string targetLabId, LaboratoryQueryRequest request)
        {
            var items = MELaboratorySampleData.FilterLaboratories(request);

            return Task.FromResult(new LaboratoryListReportDto
            {
                OperatorName = operatorName,
                QueryDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                QueryContext = "ME 實驗室範例資料（依查詢條件篩選）",
                Details = items
            });
        }

        public Task<IReadOnlyList<LaboratoryItemDto>> SearchLaboratoriesAsync(LaboratoryQueryRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(MELaboratorySampleData.FilterLaboratories(request));

        public Task<IReadOnlyList<MeReportItemDto>> GetReportsByCategoryAsync(string categoryCode, CancellationToken cancellationToken = default) =>
            Task.FromResult(MELaboratorySampleData.ReportsByCategory(categoryCode));

        public Task<MeReportItemDto?> GetReportAsync(string reportNo, CancellationToken cancellationToken = default) =>
            Task.FromResult(MELaboratorySampleData.FindReport(reportNo));
    }
}
