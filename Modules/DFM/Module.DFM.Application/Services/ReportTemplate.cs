using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ClosedXML.Excel;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;
using SGSFramework.DynamicForms.Logic;
using SGSFramework.DynamicForms.Schema;

namespace SGS.Modules.DFM.Application.Services;

/// <summary>
/// Excel 報告版型引擎：檢查上傳的 .xlsx 範本（安全與佔位符），並把單筆填寫紀錄填入範本。
/// <para>佔位符：<c>{{欄位key}}</c>；明細子表 <c>{{明細key.欄key}}</c>（該列依筆數自動複製，<c>{{明細key._no}}</c> 為序號）；
/// 系統欄位以底線開頭：<c>_documentNo、_formName、_formCode、_version、_status、_owner、_submittedAt、_exportedAt、_exportedBy</c>。
/// </para>
/// </summary>
public static partial class ReportTemplateRenderer
{
    public const long MaxTemplateBytes = 2L * 1024 * 1024;
    private const int MaxEntries = 1000;
    private const long MaxUncompressedBytes = 30L * 1024 * 1024;
    private const long MaxXmlPartBytes = 8L * 1024 * 1024;

    public static readonly IReadOnlyList<(string Token, string Label)> SystemFields =
    [
        ("_documentNo", "單號"), ("_formName", "表單名稱"), ("_formCode", "表單代碼"), ("_version", "版本"),
        ("_status", "狀態"), ("_owner", "填寫人"), ("_submittedAt", "送出時間"),
        ("_exportedAt", "匯出時間"), ("_exportedBy", "匯出者"),
    ];

    [GeneratedRegex(@"\{\{\s*([^{}]+?)\s*\}\}")]
    private static partial Regex TokenRegex();

    /// <summary>檢查範本檔：必須是不含巨集／外部連結／內嵌物件的 OpenXML 活頁簿；回傳其中的佔位符。</summary>
    public static Result<IReadOnlyList<string>> Inspect(byte[] content)
    {
        if (content.Length == 0) return Fail("請選擇要上傳的檔案。");
        if (content.Length > MaxTemplateBytes) return Fail($"範本不可超過 {MaxTemplateBytes / 1024 / 1024} MB。");
        // zip 檔頭 PK\x03\x04
        if (content.Length < 4 || content[0] != 0x50 || content[1] != 0x4B || content[2] != 0x03 || content[3] != 0x04)
            return Fail("範本必須是 Excel 活頁簿（.xlsx）。");

        try
        {
            using var zip = new ZipArchive(new MemoryStream(content, writable: false), ZipArchiveMode.Read);
            if (zip.Entries.Count > MaxEntries) return Fail("範本內容過於複雜。");
            long total = 0;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in zip.Entries)
            {
                total += e.Length;
                if (total > MaxUncompressedBytes) return Fail("範本解壓縮後過大。");
                names.Add(e.FullName);
                var n = e.FullName;
                if (n.Contains("vbaProject", StringComparison.OrdinalIgnoreCase)
                    || n.StartsWith("xl/externalLinks/", StringComparison.OrdinalIgnoreCase)
                    || n.StartsWith("xl/activeX/", StringComparison.OrdinalIgnoreCase)
                    || n.StartsWith("xl/embeddings/", StringComparison.OrdinalIgnoreCase)
                    || n.StartsWith("xl/macrosheets/", StringComparison.OrdinalIgnoreCase))
                    return Fail("範本不可含巨集、外部連結或內嵌物件。");
            }
            if (!names.Contains("[Content_Types].xml") || !names.Contains("xl/workbook.xml"))
                return Fail("範本必須是 Excel 活頁簿（.xlsx）。");

            var contentTypes = ReadText(zip, "[Content_Types].xml");
            if (contentTypes is null || contentTypes.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase))
                return Fail("不支援含巨集的活頁簿（.xlsm）。");

            var tokens = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith("xl/", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                         && (e.FullName.Contains("sharedStrings", StringComparison.OrdinalIgnoreCase) || e.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase))))
            {
                if (e.Length > MaxXmlPartBytes) return Fail("範本內容過於龐大。");
                var xml = ReadText(zip, e.FullName);
                if (xml is null) continue;
                foreach (Match m in TokenRegex().Matches(xml)) tokens.Add(m.Groups[1].Value.Trim());
            }
            return Result.Success<IReadOnlyList<string>>([.. tokens]);
        }
        catch (InvalidDataException)
        {
            return Fail("範本檔案毀損或不是 Excel 活頁簿（.xlsx）。");
        }

        static Result<IReadOnlyList<string>> Fail(string message) => Result.Failure<IReadOnlyList<string>>(DfmErrors.Validation(message, "DFM.REPORT_TEMPLATE_INVALID"));
    }

    private static string? ReadText(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        if (entry is null) return null;
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    /// <summary>範本佔位符與 Schema 比對，列出找不到對應欄位的項目。</summary>
    public static List<string> Compare(IEnumerable<string> tokens, FormSchema? schema)
    {
        var warnings = new List<string>();
        if (schema is null) return warnings;
        var system = SystemFields.Select(f => f.Token).ToHashSet(StringComparer.Ordinal);
        foreach (var raw in tokens)
        {
            var dot = raw.IndexOf('.', StringComparison.Ordinal);
            var root = dot < 0 ? raw : raw[..dot];
            if (system.Contains(raw)) continue;
            var field = schema.FindField(root);
            if (field is null || field.Component == FieldComponent.Label)
            {
                warnings.Add($"{{{{{raw}}}}}：表單沒有「{root}」欄位");
            }
            else if (dot >= 0)
            {
                var column = raw[(dot + 1)..];
                if (field.Component != FieldComponent.Repeater) warnings.Add($"{{{{{raw}}}}}：「{root}」不是明細子表");
                else if (column != "_no" && field.Columns?.Any(c => c.Key == column) != true) warnings.Add($"{{{{{raw}}}}}：明細「{root}」沒有「{column}」欄");
            }
            else if (field.Component == FieldComponent.Repeater)
            {
                warnings.Add($"{{{{{raw}}}}}：明細子表須寫成 {{{{{root}.欄位key}}}}");
            }
        }
        return warnings;
    }

    /// <summary>可用佔位符對照（供設計者複製）。</summary>
    public static List<ReportPlaceholderDto> Placeholders(FormSchema schema)
    {
        var list = new List<ReportPlaceholderDto>();
        foreach (var f in schema.AllFields().Where(f => f.HasValue))
        {
            if (f.Component == FieldComponent.Repeater)
            {
                foreach (var c in (f.Columns ?? []).Where(c => c.HasValue))
                    list.Add(new ReportPlaceholderDto($"{{{{{f.Key}.{c.Key}}}}}", $"{f.Label}／{c.Label}", c.Component == FieldComponent.Signature ? "明細欄（簽名圖）" : "明細欄"));
                list.Add(new ReportPlaceholderDto($"{{{{{f.Key}._no}}}}", $"{f.Label}／序號", "明細欄"));
            }
            else
            {
                list.Add(new ReportPlaceholderDto($"{{{{{f.Key}}}}}", f.Label, f.Component == FieldComponent.Signature ? "簽名圖" : "欄位"));
            }
        }
        list.AddRange(SystemFields.Select(s => new ReportPlaceholderDto($"{{{{{s.Token}}}}}", s.Label, "系統")));
        return list;
    }

    /// <summary>把填寫紀錄填入範本。數值欄輸出數字，其餘輸出顯示文字並防公式注入。</summary>
    public static byte[] Render(byte[] template, SubmissionDto s, IReadOnlyDictionary<Guid, string> fileNames, IReadOnlyDictionary<Guid, byte[]> signatures,
        DateTimeOffset exportedAt, string exportedBy)
    {
        var sink = new SignatureSink(signatures);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var field in s.Schema.AllFields().Where(f => f.HasValue))
        {
            if (field.Component == FieldComponent.Repeater)
            {
                var rows = new List<Dictionary<string, object?>>();
                var columns = (field.Columns ?? []).Where(c => c.HasValue).ToList();
                if (s.Data[field.Key] is JsonArray items)
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        var item = items[i] as JsonObject ?? [];
                        var row = new Dictionary<string, object?>(StringComparer.Ordinal) { ["_no"] = i + 1 };
                        foreach (var c in columns) row[c.Key] = Cell(c, item, fileNames, sink);
                        rows.Add(row);
                    }
                }
                // 無明細時保留一個空白列，避免範本中的明細列整列消失而版面錯位
                if (rows.Count == 0)
                {
                    var blank = new Dictionary<string, object?>(StringComparer.Ordinal) { ["_no"] = string.Empty };
                    foreach (var c in columns) blank[c.Key] = string.Empty;
                    rows.Add(blank);
                }
                values[field.Key] = rows;
            }
            else
            {
                values[field.Key] = Cell(field, s.Data, fileNames, sink);
            }
        }

        values["_documentNo"] = DfmValueText.Safe(s.DocumentNo);
        values["_formName"] = DfmValueText.Safe(s.FormName);
        values["_formCode"] = DfmValueText.Safe(s.FormCode);
        values["_version"] = $"v{s.VersionNumber}";
        values["_status"] = DfmValueText.StatusText(s.Status);
        values["_owner"] = DfmValueText.Safe(s.OwnerName);
        values["_submittedAt"] = DfmValueText.Time(s.SubmittedAtUtc);
        values["_exportedAt"] = DfmValueText.Time(exportedAt);
        values["_exportedBy"] = DfmValueText.Safe(exportedBy);

        using var workbook = new XLWorkbook(new MemoryStream(template, writable: false));
        foreach (var ws in workbook.Worksheets) FillSheet(ws, values);
        // 簽名圖在所有明細列複製完成後才嵌入（插列會使先放的圖片錯位）
        foreach (var ws in workbook.Worksheets) PlaceSignatures(ws, sink);
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    private static readonly System.Text.RegularExpressions.Regex RowToken = TokenRegex();

    private static void FillSheet(IXLWorksheet ws, Dictionary<string, object?> values)
    {
        var used = ws.LastCellUsed();
        if (used is null) return;
        var lastRow = used.Address.RowNumber;
        var lastCol = used.Address.ColumnNumber;

        // 由下往上處理含「明細.欄」佔位符的列：先把該列依筆數複製，再逐列填值（由下往上才不會讓尚未處理的列位移）
        for (int r = lastRow; r >= 1; r--)
        {
            string? repeater = null;
            for (int c = 1; c <= lastCol && repeater is null; c++)
            {
                var cell = ws.Cell(r, c);
                if (!IsTextCell(cell)) continue;
                foreach (System.Text.RegularExpressions.Match m in RowToken.Matches(cell.GetString()))
                {
                    var token = m.Groups[1].Value.Trim();
                    var dot = token.IndexOf('.', StringComparison.Ordinal);
                    if (dot > 0 && values.TryGetValue(token[..dot], out var v) && v is List<Dictionary<string, object?>>) { repeater = token[..dot]; break; }
                }
            }
            if (repeater is null) continue;

            var rows = (List<Dictionary<string, object?>>)values[repeater]!;
            var templateRow = ws.Row(r);
            if (rows.Count > 1)
            {
                templateRow.InsertRowsBelow(rows.Count - 1);
                for (int i = 1; i < rows.Count; i++) templateRow.CopyTo(ws.Row(r + i));
            }
            for (int i = 0; i < rows.Count; i++)
                for (int c = 1; c <= lastCol; c++) FillCell(ws.Cell(r + i, c), values, repeater, rows[i], final: false);
        }

        // 其餘（明細以外）的佔位符
        foreach (var cell in ws.CellsUsed().Where(IsTextCell).ToList())
            FillCell(cell, values, null, null, final: true);
    }

    private static bool IsTextCell(IXLCell cell) => !cell.HasFormula && cell.DataType == XLDataType.Text;

    private static void FillCell(IXLCell cell, Dictionary<string, object?> values, string? repeater, Dictionary<string, object?>? row, bool final)
    {
        if (!IsTextCell(cell)) return;
        var text = cell.GetString();
        if (!text.Contains("{{", StringComparison.Ordinal)) return;

        object? Lookup(string token)
        {
            var dot = token.IndexOf('.', StringComparison.Ordinal);
            if (dot > 0)
                return repeater is not null && row is not null && token[..dot] == repeater && row.TryGetValue(token[(dot + 1)..], out var cellValue) ? cellValue : Unresolved;
            return values.TryGetValue(token, out var v) && v is not List<Dictionary<string, object?>> ? v : Unresolved;
        }

        // 整格只有一個佔位符：保留值型別（數字維持數字，可加總、可設數字格式）
        var whole = RowToken.Match(text);
        if (whole.Success && whole.Value.Length == text.Trim().Length)
        {
            var value = Lookup(whole.Groups[1].Value.Trim());
            if (ReferenceEquals(value, Unresolved))
            {
                if (final) Assign(cell, null); // 最後一輪仍找不到：清空，不把 {{xxx}} 留在報告上
                return;
            }
            Assign(cell, value);
            return;
        }

        var result = RowToken.Replace(text, m =>
        {
            var value = Lookup(m.Groups[1].Value.Trim());
            if (ReferenceEquals(value, Unresolved)) return final ? string.Empty : m.Value;
            var piece = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            return piece.StartsWith('') ? string.Empty : piece; // 簽名圖只能獨佔一格，混在文字中的標記一律清掉
        });
        if (!string.Equals(result, text, StringComparison.Ordinal)) cell.Value = result;
    }

    private static void Assign(IXLCell cell, object? value)
    {
        switch (value)
        {
            case decimal d: cell.Value = d; break;
            case int i: cell.Value = i; break;
            case null: cell.Value = string.Empty; break;
            default: cell.SetValue(XLCellValue.FromObject(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty)); break;
        }
    }

    private static readonly object Unresolved = new();

    /// <summary>簽名欄位先以標記文字佔位，最後再換成圖片。</summary>
    private sealed class SignatureSink(IReadOnlyDictionary<Guid, byte[]> available)
    {
        private const char Mark = '';
        public List<byte[]> Images { get; } = [];

        public string Register(string? fileId)
        {
            if (!Guid.TryParse(fileId, out var id) || !available.TryGetValue(id, out var bytes)) return string.Empty;
            Images.Add(bytes);
            return $"{Mark}SIG{Images.Count - 1}{Mark}";
        }

        public int? Parse(string text) =>
            text.Length > 5 && text[0] == Mark && text[^1] == Mark && text.AsSpan(4, text.Length - 5) is var n && int.TryParse(n, out var i) && i < Images.Count ? i : null;
    }

    /// <summary>最小列高（點）：簽名圖需要足夠的高度才看得清楚。</summary>
    private const double MinSignatureRowHeightPt = 48;

    private static void PlaceSignatures(IXLWorksheet ws, SignatureSink sink)
    {
        if (sink.Images.Count == 0) return;
        foreach (var cell in ws.CellsUsed().Where(IsTextCell).ToList())
        {
            if (sink.Parse(cell.GetString()) is not { } index) continue;
            cell.Value = string.Empty;

            var area = cell.IsMerged() ? cell.MergedRange() : cell.AsRange();
            var firstRow = area.FirstRow().RowNumber();
            var heightPt = Enumerable.Range(firstRow, area.RowCount()).Sum(r => ws.Row(r).Height);
            if (heightPt < MinSignatureRowHeightPt)
            {
                ws.Row(firstRow).Height += MinSignatureRowHeightPt - heightPt;
                heightPt = MinSignatureRowHeightPt;
            }
            var widthPx = Enumerable.Range(area.FirstColumn().ColumnNumber(), area.ColumnCount()).Sum(c => ws.Column(c).Width * 7 + 5);
            var heightPx = heightPt * 96 / 72;

            var picture = ws.AddPicture(new MemoryStream(sink.Images[index], writable: false));
            picture.Placement = ClosedXML.Excel.Drawings.XLPicturePlacement.Move; // 可自訂尺寸、隨儲存格移動但不隨儲存格縮放
            var scale = Math.Min(1.0, Math.Min((widthPx - 8) / picture.Width, (heightPx - 8) / picture.Height));
            if (scale <= 0) scale = 1;
            picture.WithSize((int)Math.Max(1, picture.Width * scale), (int)Math.Max(1, picture.Height * scale)).MoveTo(area.FirstCell(), 4, 4);
        }
    }

    private static object Cell(FormFieldBase field, JsonObject container, IReadOnlyDictionary<Guid, string> fileNames, SignatureSink sink)
    {
        if (field.Component == FieldComponent.Signature) return sink.Register(JsonLogic.ToText(container[field.Key]));
        if (field.Component is FieldComponent.Number or FieldComponent.Formula
            && container[field.Key] is JsonValue v && JsonLogic.ToNumber(v) is { } n)
            return n;
        return DfmValueText.Safe(DfmValueText.Display(field, container, fileNames));
    }
}

/// <summary>報告版型的管理（上傳、啟用、預設、刪除）與匯出前的選取。</summary>
public sealed class ReportTemplateService(DFMDbContext db, DfmSchemaCache schemas, TimeProvider clock, IDfmAuditor auditor)
{
    private const int MaxTemplatesPerForm = 20;

    public async Task<Result<IReadOnlyList<ReportTemplateDto>>> ListAsync(Guid formId, bool includeDisabled, CancellationToken ct)
    {
        var def = await db.FormDefinitions.AsNoTracking().FirstOrDefaultAsync(f => f.Id == formId, ct).ConfigureAwait(false);
        if (def is null) return Result.Failure<IReadOnlyList<ReportTemplateDto>>(DfmErrors.FormNotFound);
        var schema = await PublishedSchemaAsync(def, ct).ConfigureAwait(false);

        var rows = await db.ReportTemplates.AsNoTracking().Where(t => t.FormDefinitionId == formId && (includeDisabled || t.IsEnabled))
            .OrderByDescending(t => t.IsDefault).ThenBy(t => t.Name).ToListAsync(ct).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<ReportTemplateDto>>([.. rows.Select(t => ToDto(t, schema))]);
    }

    /// <summary>匯出報告時可用的版型（啟用中；預設者在前）與各版本摘要。只回名稱與版本資訊，供填寫紀錄頁決定按鈕與版本選單。</summary>
    public async Task<IReadOnlyList<ReportTemplateOptionDto>> AvailableAsync(Guid formId, CancellationToken ct)
    {
        var templates = await db.ReportTemplates.AsNoTracking().Where(t => t.FormDefinitionId == formId && t.IsEnabled)
            .OrderByDescending(t => t.IsDefault).ThenBy(t => t.Name)
            .Select(t => new { t.Id, t.Name, t.IsDefault, t.VersionNumber, t.VersionEffectiveFromUtc, t.VersionNote })
            .ToListAsync(ct).ConfigureAwait(false);
        if (templates.Count == 0) return [];

        var ids = templates.Select(t => t.Id).ToList();
        var archived = await db.ReportTemplateVersions.AsNoTracking().Where(v => ids.Contains(v.TemplateId))
            .Select(v => new { v.TemplateId, v.VersionNumber, v.EffectiveFromUtc, v.Note }).ToListAsync(ct).ConfigureAwait(false);

        return [.. templates.Select(t => new ReportTemplateOptionDto(t.Id, t.Name, t.IsDefault, t.VersionNumber,
            [.. archived.Where(v => v.TemplateId == t.Id).Select(v => new ReportTemplateVersionOptionDto(v.VersionNumber, v.EffectiveFromUtc, v.Note))
                .Append(new ReportTemplateVersionOptionDto(t.VersionNumber, t.VersionEffectiveFromUtc, t.VersionNote))
                .OrderByDescending(v => v.VersionNumber)]))];
    }

    public async Task<Result<IReadOnlyList<ReportPlaceholderDto>>> PlaceholdersAsync(Guid formId, CancellationToken ct)
    {
        var def = await db.FormDefinitions.AsNoTracking().FirstOrDefaultAsync(f => f.Id == formId, ct).ConfigureAwait(false);
        if (def is null) return Result.Failure<IReadOnlyList<ReportPlaceholderDto>>(DfmErrors.FormNotFound);
        var schema = await PublishedSchemaAsync(def, ct).ConfigureAwait(false);
        if (schema is null) return Result.Failure<IReadOnlyList<ReportPlaceholderDto>>(Error.Conflict("DFM.NOT_PUBLISHED", "此表單尚未發佈，無法產生佔位符對照。"));
        return Result.Success<IReadOnlyList<ReportPlaceholderDto>>(ReportTemplateRenderer.Placeholders(schema));
    }

    public async Task<Result<ReportTemplateDto>> UploadAsync(Guid formId, string? name, string fileName, byte[] content, DfmActor actor, CancellationToken ct)
    {
        var def = await db.FormDefinitions.AsNoTracking().FirstOrDefaultAsync(f => f.Id == formId, ct).ConfigureAwait(false);
        if (def is null) return Result.Failure<ReportTemplateDto>(DfmErrors.FormNotFound);

        var safeName = Path.GetFileName((fileName ?? string.Empty).Trim());
        if (!safeName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            return Result.Failure<ReportTemplateDto>(DfmErrors.Validation("報告版型只接受 .xlsx 檔案。", "DFM.REPORT_TEMPLATE_INVALID"));
        var title = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(safeName) : name.Trim();
        if (title.Length is 0 or > 200) return Result.Failure<ReportTemplateDto>(DfmErrors.Validation("版型名稱長度須為 1～200 字。"));
        if (safeName.Length > 260) return Result.Failure<ReportTemplateDto>(DfmErrors.Validation("檔名過長。"));

        var inspected = ReportTemplateRenderer.Inspect(content);
        if (inspected.IsFailure) return Result.Failure<ReportTemplateDto>(inspected.Error);

        if (await db.ReportTemplates.CountAsync(t => t.FormDefinitionId == formId, ct).ConfigureAwait(false) >= MaxTemplatesPerForm)
            return Result.Failure<ReportTemplateDto>(Error.Conflict("DFM.REPORT_TEMPLATE_LIMIT", $"每張表單最多 {MaxTemplatesPerForm} 個報告版型。"));
        if (await db.ReportTemplates.AnyAsync(t => t.FormDefinitionId == formId && t.Name == title, ct).ConfigureAwait(false))
            return Result.Failure<ReportTemplateDto>(Error.Conflict("DFM.REPORT_TEMPLATE_DUPLICATE", "已有相同名稱的報告版型。"));

        var entity = new FormReportTemplate
        {
            Id = Guid.NewGuid(),
            FormDefinitionId = formId,
            Name = title,
            FileName = safeName,
            SizeBytes = content.Length,
            Content = content,
            IsEnabled = true,
            // 第一個版型自動成為預設
            IsDefault = !await db.ReportTemplates.AnyAsync(t => t.FormDefinitionId == formId && t.IsDefault, ct).ConfigureAwait(false),
            VersionNumber = 1,
            VersionEffectiveFromUtc = clock.GetUtcNow(),
            VersionCreatedBy = actor.UserName,
            CreatedBy = actor.UserName,
            CreatedAtUtc = clock.GetUtcNow(),
        };
        db.ReportTemplates.Add(entity);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        auditor.Record(DfmAuditActions.ReportTemplateChange, true, actor, "新增報告版型：{FormCode}／{Name}", def.Code, title);
        return Result.Success(ToDto(entity, await PublishedSchemaAsync(def, ct).ConfigureAwait(false)));
    }

    public async Task<Result<ReportTemplateDto>> UpdateAsync(Guid id, ReportTemplateUpdateRequest request, DfmActor actor, CancellationToken ct)
    {
        var entity = await db.ReportTemplates.FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
        if (entity is null) return Result.Failure<ReportTemplateDto>(NotFound);
        var def = await db.FormDefinitions.AsNoTracking().FirstAsync(f => f.Id == entity.FormDefinitionId, ct).ConfigureAwait(false);

        if (request.Name is not null)
        {
            var title = request.Name.Trim();
            if (title.Length is 0 or > 200) return Result.Failure<ReportTemplateDto>(DfmErrors.Validation("版型名稱長度須為 1～200 字。"));
            if (await db.ReportTemplates.AnyAsync(t => t.FormDefinitionId == entity.FormDefinitionId && t.Name == title && t.Id != id, ct).ConfigureAwait(false))
                return Result.Failure<ReportTemplateDto>(Error.Conflict("DFM.REPORT_TEMPLATE_DUPLICATE", "已有相同名稱的報告版型。"));
            entity.Name = title;
        }
        if (request.IsEnabled is { } enabled)
        {
            entity.IsEnabled = enabled;
            if (!enabled) entity.IsDefault = false; // 停用的版型不可當預設
        }
        if (request.IsDefault == true)
        {
            if (!entity.IsEnabled) return Result.Failure<ReportTemplateDto>(DfmErrors.Validation("停用中的版型不可設為預設。"));
            foreach (var other in await db.ReportTemplates.Where(t => t.FormDefinitionId == entity.FormDefinitionId && t.IsDefault && t.Id != id).ToListAsync(ct).ConfigureAwait(false))
                other.IsDefault = false;
            entity.IsDefault = true;
        }
        else if (request.IsDefault == false)
        {
            entity.IsDefault = false;
        }
        entity.UpdatedBy = actor.UserName;
        entity.UpdatedAtUtc = clock.GetUtcNow();
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        auditor.Record(DfmAuditActions.ReportTemplateChange, true, actor, "修改報告版型：{FormCode}／{Name}", def.Code, entity.Name);
        return Result.Success(ToDto(entity, await PublishedSchemaAsync(def, ct).ConfigureAwait(false)));
    }

    public async Task<Result> DeleteAsync(Guid id, DfmActor actor, CancellationToken ct)
    {
        var entity = await db.ReportTemplates.FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
        if (entity is null) return Result.Failure(NotFound);
        var code = await db.FormDefinitions.AsNoTracking().Where(f => f.Id == entity.FormDefinitionId).Select(f => f.Code).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        db.ReportTemplates.Remove(entity);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        auditor.Record(DfmAuditActions.ReportTemplateChange, true, actor, "刪除報告版型：{FormCode}／{Name}", code ?? string.Empty, entity.Name);
        return Result.Success();
    }

    public async Task<Result<(string FileName, byte[] Content)>> DownloadAsync(Guid id, CancellationToken ct)
    {
        var t = await db.ReportTemplates.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        return t is null ? Result.Failure<(string, byte[])>(NotFound) : Result.Success((t.FileName, t.Content));
    }

    // ===================== 版本 =====================

    private const int MaxVersionsPerTemplate = 50;

    /// <summary>為版型上傳新版本：目前版本封存為歷史版本，新內容成為目前版本。</summary>
    public async Task<Result<ReportTemplateDto>> AddVersionAsync(Guid id, string fileName, byte[] content, string? note, DfmActor actor, CancellationToken ct)
    {
        var safeName = Path.GetFileName((fileName ?? string.Empty).Trim());
        if (!safeName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) || safeName.Length > 260)
            return Result.Failure<ReportTemplateDto>(DfmErrors.Validation("報告版型只接受 .xlsx 檔案。", "DFM.REPORT_TEMPLATE_INVALID"));
        var inspected = ReportTemplateRenderer.Inspect(content);
        if (inspected.IsFailure) return Result.Failure<ReportTemplateDto>(inspected.Error);
        return await ApplyNewVersionAsync(id, safeName, content, note, actor, ct).ConfigureAwait(false);
    }

    /// <summary>還原：以指定舊版本的內容建立一個新的目前版本（歷程只增不減，不改寫舊版本）。</summary>
    public async Task<Result<ReportTemplateDto>> RestoreVersionAsync(Guid id, int versionNumber, DfmActor actor, CancellationToken ct)
    {
        var template = await db.ReportTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
        if (template is null) return Result.Failure<ReportTemplateDto>(NotFound);
        if (versionNumber == template.VersionNumber) return Result.Failure<ReportTemplateDto>(DfmErrors.Validation("這已經是目前版本，無須還原。"));
        var old = await db.ReportTemplateVersions.AsNoTracking().FirstOrDefaultAsync(v => v.TemplateId == id && v.VersionNumber == versionNumber, ct).ConfigureAwait(false);
        if (old is null) return Result.Failure<ReportTemplateDto>(VersionNotFound);
        return await ApplyNewVersionAsync(id, old.FileName, old.Content, $"還原自 v{versionNumber}", actor, ct).ConfigureAwait(false);
    }

    private async Task<Result<ReportTemplateDto>> ApplyNewVersionAsync(Guid id, string fileName, byte[] content, string? note, DfmActor actor, CancellationToken ct)
    {
        var entity = await db.ReportTemplates.FirstOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
        if (entity is null) return Result.Failure<ReportTemplateDto>(NotFound);
        if (entity.VersionNumber >= MaxVersionsPerTemplate)
            return Result.Failure<ReportTemplateDto>(Error.Conflict("DFM.REPORT_TEMPLATE_VERSION_LIMIT", $"每個報告版型最多 {MaxVersionsPerTemplate} 個版本。"));
        var trimmedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (trimmedNote is { Length: > 500 }) return Result.Failure<ReportTemplateDto>(DfmErrors.Validation("版本說明不可超過 500 字。"));

        var now = clock.GetUtcNow();
        db.ReportTemplateVersions.Add(new FormReportTemplateVersion
        {
            Id = Guid.NewGuid(),
            TemplateId = entity.Id,
            VersionNumber = entity.VersionNumber,
            FileName = entity.FileName,
            SizeBytes = entity.SizeBytes,
            Content = entity.Content,
            Note = entity.VersionNote,
            EffectiveFromUtc = entity.VersionEffectiveFromUtc,
            SupersededAtUtc = now,
            CreatedBy = entity.VersionCreatedBy ?? entity.CreatedBy,
            CreatedAtUtc = now,
        });
        entity.FileName = fileName;
        entity.SizeBytes = content.Length;
        entity.Content = content;
        entity.VersionNumber++;
        entity.VersionEffectiveFromUtc = now;
        entity.VersionNote = trimmedNote;
        entity.VersionCreatedBy = actor.UserName;
        entity.UpdatedBy = actor.UserName;
        entity.UpdatedAtUtc = now;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        var def = await db.FormDefinitions.AsNoTracking().FirstAsync(f => f.Id == entity.FormDefinitionId, ct).ConfigureAwait(false);
        auditor.Record(DfmAuditActions.ReportTemplateChange, true, actor, "報告版型新版本：{FormCode}／{Name} v{Version}", def.Code, entity.Name, entity.VersionNumber);
        return Result.Success(ToDto(entity, await PublishedSchemaAsync(def, ct).ConfigureAwait(false)));
    }

    public async Task<Result<IReadOnlyList<ReportTemplateVersionDto>>> ListVersionsAsync(Guid id, CancellationToken ct)
    {
        var t = await db.ReportTemplates.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.VersionNumber, x.FileName, x.SizeBytes, x.VersionNote, x.VersionEffectiveFromUtc, x.VersionCreatedBy, x.CreatedBy }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (t is null) return Result.Failure<IReadOnlyList<ReportTemplateVersionDto>>(NotFound);
        var archived = await db.ReportTemplateVersions.AsNoTracking().Where(v => v.TemplateId == id)
            .Select(v => new ReportTemplateVersionDto(v.VersionNumber, v.FileName, v.SizeBytes, v.Note, v.EffectiveFromUtc, v.SupersededAtUtc, false, v.CreatedBy))
            .ToListAsync(ct).ConfigureAwait(false);
        archived.Add(new ReportTemplateVersionDto(t.VersionNumber, t.FileName, t.SizeBytes, t.VersionNote, t.VersionEffectiveFromUtc, null, true, t.VersionCreatedBy ?? t.CreatedBy));
        return Result.Success<IReadOnlyList<ReportTemplateVersionDto>>([.. archived.OrderByDescending(v => v.VersionNumber)]);
    }

    public async Task<Result<(string FileName, byte[] Content)>> DownloadVersionAsync(Guid id, int versionNumber, CancellationToken ct)
    {
        var t = await db.ReportTemplates.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (t is null) return Result.Failure<(string, byte[])>(NotFound);
        if (versionNumber == t.VersionNumber) return Result.Success((t.FileName, t.Content));
        var v = await db.ReportTemplateVersions.AsNoTracking().FirstOrDefaultAsync(x => x.TemplateId == id && x.VersionNumber == versionNumber, ct).ConfigureAwait(false);
        return v is null ? Result.Failure<(string, byte[])>(VersionNotFound) : Result.Success((v.FileName, v.Content));
    }

    /// <summary>決定匯出實際使用的版本內容：指定版本 &gt; 送出當時生效版本（AsOfSubmission）&gt; 最新版。</summary>
    public async Task<Result<(int Version, byte[] Content)>> ResolveContentAsync(FormReportTemplate t, ReportSelection selection, DateTimeOffset? submittedAt, CancellationToken ct)
    {
        int? wanted = selection.Version;
        if (wanted is null && selection.AsOfSubmission && submittedAt is { } at)
        {
            var effective = await db.ReportTemplateVersions.AsNoTracking().Where(v => v.TemplateId == t.Id)
                .Select(v => new { v.VersionNumber, v.EffectiveFromUtc }).ToListAsync(ct).ConfigureAwait(false);
            effective.Add(new { t.VersionNumber, EffectiveFromUtc = t.VersionEffectiveFromUtc });
            // 送出時間之前最後生效的版本；若早於所有版本的生效時間（版型是事後才建立的），用最早的版本
            wanted = effective.Where(v => v.EffectiveFromUtc <= at).OrderByDescending(v => v.VersionNumber).Select(v => (int?)v.VersionNumber).FirstOrDefault()
                     ?? effective.Min(v => v.VersionNumber);
        }

        if (wanted is null || wanted == t.VersionNumber) return Result.Success((t.VersionNumber, t.Content));
        var old = await db.ReportTemplateVersions.AsNoTracking().FirstOrDefaultAsync(v => v.TemplateId == t.Id && v.VersionNumber == wanted, ct).ConfigureAwait(false);
        return old is null ? Result.Failure<(int, byte[])>(VersionNotFound) : Result.Success((old.VersionNumber, old.Content));
    }

    private static Error VersionNotFound => Error.NotFound("DFM.REPORT_TEMPLATE_VERSION_NOT_FOUND", "報告版型的指定版本不存在。");

    /// <summary>匯出前取得要用的版型：指定者須屬於該表單且啟用；未指定則用預設，再退而用唯一啟用者。</summary>
    public async Task<Result<FormReportTemplate>> ResolveAsync(Guid formId, Guid? templateId, CancellationToken ct)
    {
        FormReportTemplate? t;
        if (templateId is { } id)
        {
            t = await db.ReportTemplates.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.FormDefinitionId == formId, ct).ConfigureAwait(false);
            if (t is null) return Result.Failure<FormReportTemplate>(NotFound);
            if (!t.IsEnabled) return Result.Failure<FormReportTemplate>(Error.Conflict("DFM.REPORT_TEMPLATE_DISABLED", "此報告版型已停用。"));
            return Result.Success(t);
        }

        var enabled = await db.ReportTemplates.AsNoTracking().Where(x => x.FormDefinitionId == formId && x.IsEnabled).OrderByDescending(x => x.IsDefault).ThenBy(x => x.Name).Take(2).ToListAsync(ct).ConfigureAwait(false);
        t = enabled.FirstOrDefault(x => x.IsDefault) ?? (enabled.Count == 1 ? enabled[0] : null);
        return t is null
            ? Result.Failure<FormReportTemplate>(Error.Conflict("DFM.REPORT_TEMPLATE_NONE", enabled.Count == 0 ? "此表單尚未設定報告版型。" : "此表單有多個報告版型，請選擇其一。"))
            : Result.Success(t);
    }

    private static Error NotFound => Error.NotFound("DFM.REPORT_TEMPLATE_NOT_FOUND", "報告版型不存在。");

    private async Task<FormSchema?> PublishedSchemaAsync(FormDefinition def, CancellationToken ct) =>
        def.PublishedVersionId is { } v ? await schemas.GetAsync(db, v, ct).ConfigureAwait(false) : null;

    private static ReportTemplateDto ToDto(FormReportTemplate t, FormSchema? schema)
    {
        // 僅在需要比對時才解析範本（摘要列表以 AsNoTracking 載入全部欄位，量小：每表單上限 20 個、每個上限 2 MB）
        var tokens = ReportTemplateRenderer.Inspect(t.Content) is { IsSuccess: true } r ? r.Value : [];
        return new ReportTemplateDto(t.Id, t.FormDefinitionId, t.Name, t.FileName, t.SizeBytes, t.IsEnabled, t.IsDefault,
            tokens, ReportTemplateRenderer.Compare(tokens, schema), t.UpdatedAtUtc ?? t.CreatedAtUtc, t.VersionNumber);
    }
}
