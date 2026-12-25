using SGS.Modules.ORG.Application.Reports.Dtos;

namespace SGS.Modules.ORG.Application.Reports.Samples
{
    /// <summary>
    /// ME 實驗室報表的「範例資料」（記憶體、唯讀，僅供展示動態規則與報表流程，重啟不變）。
    /// 日後改為真實資料時，只需替換 <see cref="Services.LaboratoryQueryService"/> 的資料來源。
    /// </summary>
    public static class MELaboratorySampleData
    {
        /// <summary>範例實驗室：涵蓋 ME／SL 類別、啟用／停用，並含長名稱以測試版面截斷。</summary>
        public static IReadOnlyList<LaboratoryItemDto> Laboratories { get; } =
        [
            new() { LabCode = "ME-WG01", LabName = "五股環境化學實驗室", Category = "ME", Location = "新北市五股區", Manager = "林志明", Status = "Active" },
            new() { LabCode = "ME-WG02", LabName = "五股機械性能測試實驗室", Category = "ME", Location = "新北市五股區", Manager = "陳怡君", Status = "Active" },
            new() { LabCode = "ME-KH01", LabName = "高雄材料分析實驗室", Category = "ME", Location = "高雄市前鎮區", Manager = "黃建宏", Status = "Active" },
            new() { LabCode = "ME-KH02", LabName = "高雄金屬材料耐候與腐蝕加速老化測試暨可靠度驗證中心", Category = "ME", Location = "高雄市前鎮區加工出口區", Manager = "王俊傑", Status = "Active" },
            new() { LabCode = "ME-HC01", LabName = "新竹電子元件實驗室", Category = "ME", Location = "新竹縣竹北市", Manager = "吳佩珊", Status = "Inactive" },
            new() { LabCode = "SL-KH01", LabName = "高雄軟性材料實驗室", Category = "SL", Location = "高雄市前鎮區", Manager = "張雅婷", Status = "Active" },
            new() { LabCode = "SL-TP01", LabName = "台北消費品實驗室", Category = "SL", Location = "台北市南港區", Manager = "李宗翰", Status = "Active" },
            new() { LabCode = "SL-TC01", LabName = "台中紡織實驗室", Category = "SL", Location = "台中市西屯區", Manager = "蔡宛庭", Status = "Inactive" }
        ];

        /// <summary>範例報告類別（代碼 → 名稱），與動態規則預設的 ENV／ISO14064／CARBON 對應。</summary>
        public static IReadOnlyList<(string Code, string Name)> ReportCategories { get; } =
        [
            ("ENV", "環境檢測"),
            ("ISO14064", "ISO 14064 溫室氣體"),
            ("CARBON", "碳足跡")
        ];

        /// <summary>範例報告：每個類別數筆，狀態含草稿、審核中、已發行。</summary>
        public static IReadOnlyList<MeReportItemDto> Reports { get; } = BuildReports();

        /// <summary>依關鍵字（代碼、名稱、位置、負責人）、類別與狀態篩選實驗室；皆不分大小寫、空值不篩選。</summary>
        public static IReadOnlyList<LaboratoryItemDto> FilterLaboratories(LaboratoryQueryRequest? request)
        {
            IEnumerable<LaboratoryItemDto> query = Laboratories;
            if (request is null) return query.ToList();

            if (!string.IsNullOrWhiteSpace(request.Keyword))
            {
                var k = request.Keyword.Trim();
                query = query.Where(l =>
                    Contains(l.LabCode, k) || Contains(l.LabName, k) || Contains(l.Location, k) || Contains(l.Manager, k));
            }

            if (!string.IsNullOrWhiteSpace(request.Category))
            {
                var c = request.Category.Trim();
                query = query.Where(l => string.Equals(l.Category, c, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(request.Status))
            {
                var s = request.Status.Trim();
                query = query.Where(l => string.Equals(l.Status, s, StringComparison.OrdinalIgnoreCase));
            }

            return query.ToList();
        }

        /// <summary>某報告類別的範例報告（不分大小寫；未知或空白類別回空集合），依日期新到舊。</summary>
        public static IReadOnlyList<MeReportItemDto> ReportsByCategory(string? categoryCode) =>
            string.IsNullOrWhiteSpace(categoryCode)
                ? []
                : Reports.Where(r => string.Equals(r.CategoryCode, categoryCode.Trim(), StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(r => r.ReportDate).ThenBy(r => r.ReportNo).ToList();

        /// <summary>依報告編號找範例報告（不分大小寫）；找不到回 null。</summary>
        public static MeReportItemDto? FindReport(string? reportNo) =>
            string.IsNullOrWhiteSpace(reportNo)
                ? null
                : Reports.FirstOrDefault(r => string.Equals(r.ReportNo, reportNo.Trim(), StringComparison.OrdinalIgnoreCase));

        private static bool Contains(string? source, string keyword) =>
            source?.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true;

        private static List<MeReportItemDto> BuildReports()
        {
            static MeReportItemDto R(string no, string title, string cat, string catName, string lab, string status, int y, int m, int d, string analyst) =>
                new() { ReportNo = no, Title = title, CategoryCode = cat, CategoryName = catName, LabCode = lab, Status = status, ReportDate = new DateOnly(y, m, d), Analyst = analyst };

            return
            [
                R("ENV-2026-0012", "五股廠區放流水重金屬檢測報告", "ENV", "環境檢測", "ME-WG01", "Published", 2026, 11, 18, "林志明"),
                R("ENV-2026-0015", "高雄廠區排放空氣污染物 PM2.5 監測報告", "ENV", "環境檢測", "ME-KH01", "Published", 2026, 11, 22, "黃建宏"),
                R("ENV-2026-0019", "五股土壤與地下水污染調查（第二季）", "ENV", "環境檢測", "ME-WG01", "Reviewing", 2026, 11, 28, "陳怡君"),
                R("ENV-2026-0021", "高雄加工出口區廠界噪音量測報告", "ENV", "環境檢測", "ME-KH02", "Draft", 2026, 12, 2, "王俊傑"),
                R("GHG-2026-0004", "2025 年度組織型溫室氣體盤查報告（範疇一、二）", "ISO14064", "ISO 14064 溫室氣體", "ME-WG01", "Published", 2026, 10, 30, "林志明"),
                R("GHG-2026-0005", "2025 年度範疇三上游運輸排放估算報告", "ISO14064", "ISO 14064 溫室氣體", "ME-KH01", "Reviewing", 2026, 11, 25, "黃建宏"),
                R("GHG-2026-0007", "溫室氣體減量專案查證前自評報告", "ISO14064", "ISO 14064 溫室氣體", "ME-WG02", "Draft", 2026, 12, 1, "陳怡君"),
                R("CFP-2026-0003", "高耐候不鏽鋼板產品碳足跡報告（ISO 14067）", "CARBON", "碳足跡", "ME-KH02", "Published", 2026, 11, 12, "王俊傑"),
                R("CFP-2026-0006", "五股廠區電動工具產品碳足跡盤查", "CARBON", "碳足跡", "ME-WG02", "Reviewing", 2026, 11, 29, "陳怡君"),
                R("CFP-2026-0008", "再生鋁材原料碳排放因子比對報告", "CARBON", "碳足跡", "ME-KH01", "Draft", 2026, 12, 3, "黃建宏")
            ];
        }
    }
}
