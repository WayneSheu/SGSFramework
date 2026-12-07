namespace SGS.Modules.ORG.Application.Reports.Dtos
{
    /// <summary>
    /// ME 實驗室報表範例：依報告類別檢視的報告項目。
    /// </summary>
    public sealed class MeReportItemDto
    {
        public string ReportNo { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string CategoryCode { get; set; } = string.Empty;
        public string CategoryName { get; set; } = string.Empty;
        public string LabCode { get; set; } = string.Empty;

        /// <summary>Draft 草稿、Reviewing 審核中、Published 已發行。</summary>
        public string Status { get; set; } = string.Empty;

        public DateOnly ReportDate { get; set; }
        public string Analyst { get; set; } = string.Empty;
    }
}
