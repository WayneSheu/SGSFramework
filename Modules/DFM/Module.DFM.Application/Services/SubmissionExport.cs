using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniExcelLibs;
using MiniExcelLibs.OpenXml;
using QuestPDF;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;
using SGSFramework.DynamicForms.Engine;
using SGSFramework.DynamicForms.Logic;
using SGSFramework.DynamicForms.Schema;

namespace SGS.Modules.DFM.Application.Services;

/// <summary>匯出檔（檔名、內容類型、內容）。</summary>
public sealed record DfmExportFile(string FileName, string ContentType, byte[] Content);

/// <summary>欄位值的顯示文字：選項以 *_label 快照為準、布林顯示是/否、檔案顯示檔名。</summary>
public static class DfmValueText
{
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);

    public static string Time(DateTimeOffset? value) =>
        value is { } v ? v.ToOffset(Taipei).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : string.Empty;

    /// <summary>數值顯示：千分位；小數位數取欄位 Precision，未設定則用 <paramref name="fallbackDecimals"/>（預設依值本身）。</summary>
    public static string Number(decimal n, int? precision, int? fallbackDecimals = null)
    {
        var decimals = Math.Clamp(precision ?? fallbackDecimals ?? Decimals(n), 0, 10);
        return n.ToString("N" + decimals, CultureInfo.InvariantCulture);
    }

    /// <summary>值本身的小數位數（1250.50 → 1；800 → 0）。</summary>
    public static int Decimals(decimal n)
    {
        var normalized = n / 1.0000000000000000000000000000m; // 去除尾端 0
        return Math.Min((decimal.GetBits(normalized)[3] >> 16) & 0xFF, 10);
    }

    public static string Display(FormFieldBase field, JsonObject container, IReadOnlyDictionary<Guid, string>? fileNames = null, int? fallbackDecimals = null)
    {
        var value = container[field.Key];
        if (JsonLogic.IsBlank(value)) return string.Empty;

        if (field.Component is FieldComponent.Number or FieldComponent.Formula
            && value is JsonValue nv && JsonLogic.ToNumber(nv) is { } num)
            return Number(num, field.Precision, fallbackDecimals);

        var label = container[FormPaths.LabelKey(field.Key)];
        if (!JsonLogic.IsBlank(label)) return Join(label);

        return field.Component switch
        {
            FieldComponent.Checkbox => JsonLogic.IsTruthy(value) ? "是" : "否",
            FieldComponent.FileUpload or FieldComponent.Signature => string.Join("、", Items(value).Select(v =>
                Guid.TryParse(v, out var id) && fileNames is not null && fileNames.TryGetValue(id, out var name) ? name : "（檔案）")),
            FieldComponent.Repeater => value is JsonArray rows ? $"{rows.Count} 列" : string.Empty,
            _ => Join(value),
        };
    }

    private static IEnumerable<string> Items(JsonNode? node) => node switch
    {
        JsonArray arr => arr.Select(x => JsonLogic.ToText(x)).Where(x => x.Length > 0),
        null => [],
        _ => [JsonLogic.ToText(node)],
    };

    private static string Join(JsonNode? node) => string.Join("、", Items(node));

    /// <summary>防止 Excel 公式注入：以 = + - @ 或控制字元開頭的文字前置單引號。</summary>
    public static string Safe(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n' ? "'" + value : value;
    }

    public static string StatusText(SubmissionStatus status) => status switch
    {
        SubmissionStatus.Draft => "草稿",
        SubmissionStatus.Submitted => "已送出",
        SubmissionStatus.Voided => "已作廢",
        _ => status.ToString(),
    };
}

/// <summary>單筆填寫紀錄 PDF（A4，Noto Sans TC）：依步驟列出欄位，明細子表以表格呈現，簽名嵌入圖檔，附件列檔名。</summary>
public static class SubmissionPdf
{
    private const string FontFamily = "Noto Sans TC";
    private const string FallbackFontFamily = "Microsoft JhengHei";
    private static readonly string HeaderBlue = Colors.Blue.Darken3;

    static SubmissionPdf()
    {
        Settings.CheckIfAllTextGlyphsAreAvailable = false;
    }

    public static byte[] Build(SubmissionDto s, IReadOnlyDictionary<Guid, string> fileNames, IReadOnlyDictionary<Guid, byte[]> signatures,
        DateTimeOffset generatedAt, string generatedBy)
    {
        ArgumentNullException.ThrowIfNull(s);
        var schema = s.Schema;
        var data = s.Data;

        return Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(1.6f, Unit.Centimetre);
            page.DefaultTextStyle(x => x.FontFamily(FontFamily).Fallback(y => y.FontFamily(FallbackFontFamily)).FontSize(10).FontColor(Colors.Grey.Darken4).LineHeight(1.35f));

            page.Header().Column(col =>
            {
                col.Item().Text(s.FormName).FontSize(16).Bold().FontColor(HeaderBlue);
                col.Item().PaddingTop(2).Text(
                    $"單號：{(string.IsNullOrEmpty(s.DocumentNo) ? "（未送出）" : s.DocumentNo)}　版本：v{s.VersionNumber}　狀態：{DfmValueText.StatusText(s.Status)}").SemiBold();
                col.Item().Text($"填寫人：{s.OwnerName}　送出時間：{DfmValueText.Time(s.SubmittedAtUtc)}").FontSize(9);
                if (s.Status == SubmissionStatus.Voided)
                    col.Item().PaddingTop(2).Text($"已作廢（{s.VoidedBy}，{DfmValueText.Time(s.VoidedAtUtc)}）：{s.VoidReason}").Bold().FontColor(Colors.Red.Darken2);
                else if (s.Status == SubmissionStatus.Draft)
                    col.Item().PaddingTop(2).Text("草稿，尚未正式送出").Bold().FontColor(Colors.Red.Darken2);
                col.Item().PaddingTop(4).LineHorizontal(1).LineColor(HeaderBlue);
            });

            page.Content().PaddingVertical(8).Column(col =>
            {
                col.Spacing(6);
                foreach (var step in schema.Steps)
                {
                    var fields = step.Fields.Where(f => f.HasValue || f.Component == FieldComponent.Label).ToList();
                    if (fields.Count == 0) continue;
                    if (schema.Steps.Count > 1) col.Item().PaddingTop(4).Text(step.Title).FontSize(12).Bold().FontColor(HeaderBlue);

                    foreach (var field in fields)
                    {
                        switch (field.Component)
                        {
                            case FieldComponent.Label:
                                col.Item().Text(field.Label).Italic().FontColor(Colors.Grey.Darken2);
                                break;
                            case FieldComponent.Repeater:
                                RepeaterTable(col, field, data[field.Key] as JsonArray, fileNames);
                                break;
                            case FieldComponent.Signature:
                                Signature(col, field, data, signatures);
                                break;
                            default:
                                col.Item().Row(row =>
                                {
                                    row.ConstantItem(130).Text(field.Label).SemiBold();
                                    row.RelativeItem().Text(Text(DfmValueText.Display(field, data, fileNames)));
                                });
                                break;
                        }
                    }
                }
            });

            page.Footer().Row(row =>
            {
                row.RelativeItem().Text($"{DfmValueText.Time(generatedAt)}（UTC+8）由 {generatedBy} 產生").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                row.AutoItem().Text(t =>
                {
                    t.CurrentPageNumber().FontSize(7.5f);
                    t.Span(" / ").FontSize(7.5f);
                    t.TotalPages().FontSize(7.5f);
                });
            });
        })).GeneratePdf();
    }

    private static string Text(string value) => value.Length == 0 ? "—" : value;

    private static void Signature(ColumnDescriptor col, FormField field, JsonObject data, IReadOnlyDictionary<Guid, byte[]> signatures)
    {
        col.Item().Row(row =>
        {
            row.ConstantItem(130).Text(field.Label).SemiBold();
            var text = JsonLogic.ToText(data[field.Key]);
            if (Guid.TryParse(text, out var id) && signatures.TryGetValue(id, out var bytes))
                row.RelativeItem().MaxHeight(70).AlignLeft().Image(bytes, ImageScaling.FitArea);
            else
                row.RelativeItem().Text(text.Length == 0 ? "—" : "（簽名圖檔無法讀取）");
        });
    }

    private static void RepeaterTable(ColumnDescriptor col, FormField field, JsonArray? rows, IReadOnlyDictionary<Guid, string> fileNames)
    {
        var columns = (field.Columns ?? []).Where(c => c.HasValue).ToList();
        col.Item().PaddingTop(2).Text(field.Label).SemiBold();
        if (rows is not { Count: > 0 } || columns.Count == 0)
        {
            col.Item().Text("（無資料）").FontColor(Colors.Grey.Darken1);
            return;
        }

        // 數值欄未設 Precision 時，同欄各列統一為該欄最大小數位數，千分位並靠右對齊
        var colDecimals = columns
            .Where(c => c.Component is FieldComponent.Number or FieldComponent.Formula)
            .ToDictionary(c => c.Key, c => rows.OfType<JsonObject>()
                .Select(r => r[c.Key] is JsonValue jv && JsonLogic.ToNumber(jv) is { } n ? DfmValueText.Decimals(n) : 0)
                .DefaultIfEmpty(0).Max());

        col.Item().Table(t =>
        {
            t.ColumnsDefinition(x =>
            {
                x.ConstantColumn(28);
                foreach (var _ in columns) x.RelativeColumn();
            });
            t.Header(h =>
            {
                h.Cell().Element(Head).Text("#");
                foreach (var c in columns) h.Cell().Element(Head).Text(c.Label);
            });
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i] as JsonObject ?? [];
                t.Cell().Element(Cell).Text((i + 1).ToString(CultureInfo.InvariantCulture));
                foreach (var c in columns)
                {
                    var isNum = c.Component is FieldComponent.Number or FieldComponent.Formula;
                    var cell = t.Cell().Element(Cell);
                    var text = DfmValueText.Display(c, row, fileNames, isNum ? colDecimals[c.Key] : null);
                    (isNum ? cell.AlignRight() : cell).Text(text);
                }
            }
        });

        static IContainer Head(IContainer x) => x.Background(Colors.Grey.Lighten3).Border(0.5f).BorderColor(Colors.Grey.Lighten1).Padding(3).DefaultTextStyle(s => s.SemiBold().FontSize(9));
        static IContainer Cell(IContainer x) => x.Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3).DefaultTextStyle(s => s.FontSize(9));
    }
}

/// <summary>
/// 填寫紀錄 Excel（Master-Detail）：主表一張工作表（單號、狀態、填寫人、送出時間、版本 + 各版本頂層欄位聯集），
/// 每個明細子表一張工作表（以單號關聯）；表頭文字以最新版本的欄位標籤為準。所有文字經 <see cref="DfmValueText.Safe"/> 防公式注入。
/// </summary>
public static class SubmissionExcelExporter
{
    public sealed record ExportRow(FormSubmission Submission, FormSchema Schema, JsonObject Data);

    public static Dictionary<string, object> BuildSheets(string formName, IReadOnlyList<ExportRow> rows, IReadOnlyDictionary<Guid, string> fileNames,
        DateTimeOffset exportedAt, string exportedBy)
    {
        // 欄位聯集：依版本由新到舊決定標籤，依出現順序決定欄位順序
        var latestFirst = rows.OrderByDescending(r => r.Submission.VersionNumber).Select(r => r.Schema).Distinct().ToList();
        var topFields = new List<FormField>();
        var repeaters = new List<FormField>();
        var repeaterColumns = new Dictionary<string, List<FormField>>(StringComparer.Ordinal);
        foreach (var schema in latestFirst)
        {
            foreach (var f in schema.AllFields().Where(f => f.HasValue))
            {
                if (f.Component == FieldComponent.Repeater)
                {
                    if (!repeaterColumns.TryGetValue(f.Key, out var cols)) { repeaterColumns[f.Key] = cols = []; repeaters.Add(f); }
                    foreach (var c in (f.Columns ?? []).Where(c => c.HasValue && cols.All(x => x.Key != c.Key))) cols.Add(c);
                }
                else if (topFields.All(x => x.Key != f.Key))
                {
                    topFields.Add(f);
                }
            }
        }

        var headers = UniqueHeaders(["單號", "狀態", "填寫人", "送出時間", "版本"], topFields.Select(f => f.Label));
        var master = new List<Dictionary<string, object>>();
        foreach (var r in rows)
        {
            var s = r.Submission;
            var line = new Dictionary<string, object>
            {
                [headers[0]] = DfmValueText.Safe(s.DocumentNo),
                [headers[1]] = DfmValueText.StatusText(s.Status),
                [headers[2]] = DfmValueText.Safe(s.OwnerName),
                [headers[3]] = DfmValueText.Time(s.SubmittedAtUtc),
                [headers[4]] = s.VersionNumber,
            };
            for (int i = 0; i < topFields.Count; i++)
                line[headers[5 + i]] = CellValue(topFields[i], r.Data, fileNames);
            master.Add(line);
        }
        if (master.Count == 0) master.Add(headers.ToDictionary(h => h, _ => (object)string.Empty));

        var sheets = new Dictionary<string, object> { ["填寫紀錄"] = master };
        var usedNames = new HashSet<string>(sheets.Keys, StringComparer.OrdinalIgnoreCase) { "匯出資訊" };
        foreach (var rep in repeaters)
        {
            var cols = repeaterColumns[rep.Key];
            var detailHeaders = UniqueHeaders(["單號", "列"], cols.Select(c => c.Label));
            var detail = new List<Dictionary<string, object>>();
            foreach (var r in rows)
            {
                if (r.Data[rep.Key] is not JsonArray items) continue;
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i] as JsonObject ?? [];
                    var line = new Dictionary<string, object>
                    {
                        [detailHeaders[0]] = DfmValueText.Safe(r.Submission.DocumentNo),
                        [detailHeaders[1]] = i + 1,
                    };
                    for (int c = 0; c < cols.Count; c++) line[detailHeaders[2 + c]] = CellValue(cols[c], item, fileNames);
                    detail.Add(line);
                }
            }
            if (detail.Count == 0) detail.Add(detailHeaders.ToDictionary(h => h, _ => (object)string.Empty));
            sheets[SheetName(rep.Label, usedNames)] = detail;
        }

        sheets["匯出資訊"] = new List<Dictionary<string, object>>
        {
            new() { ["項目"] = "表單", ["內容"] = DfmValueText.Safe(formName) },
            new() { ["項目"] = "筆數", ["內容"] = rows.Count.ToString(CultureInfo.InvariantCulture) },
            new() { ["項目"] = "匯出時間（UTC+8）", ["內容"] = DfmValueText.Time(exportedAt) },
            new() { ["項目"] = "匯出者", ["內容"] = DfmValueText.Safe(exportedBy) },
        };
        return sheets;
    }

    public static async Task<byte[]> WriteAsync(Dictionary<string, object> sheets, CancellationToken ct)
    {
        var configuration = new OpenXmlConfiguration { AutoFilter = true, FreezeRowCount = 1, FastMode = true, EnableAutoWidth = true, TableStyles = TableStyles.Default };
        using var stream = new MemoryStream();
        await stream.SaveAsAsync(sheets, configuration: configuration, cancellationToken: ct).ConfigureAwait(false);
        return stream.ToArray();
    }

    /// <summary>數值欄位輸出數字（Excel 可加總），其餘輸出顯示文字。</summary>
    private static object CellValue(FormFieldBase field, JsonObject container, IReadOnlyDictionary<Guid, string> fileNames)
    {
        if (field.Component is FieldComponent.Number or FieldComponent.Formula
            && container[field.Key] is JsonValue v && JsonLogic.ToNumber(v) is { } n)
            return n;
        return DfmValueText.Safe(DfmValueText.Display(field, container, fileNames));
    }

    /// <summary>表頭不可重複（不同欄位可能同名）：重複者加上序號。</summary>
    private static List<string> UniqueHeaders(IEnumerable<string> fixedHeaders, IEnumerable<string> labels)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in fixedHeaders.Concat(labels))
        {
            var name = DfmValueText.Safe(string.IsNullOrWhiteSpace(raw) ? "欄位" : raw.Trim());
            var candidate = name;
            for (int i = 2; !used.Add(candidate); i++) candidate = $"{name} ({i})";
            result.Add(candidate);
        }
        return result;
    }

    /// <summary>工作表名稱：最多 31 字、不可含 []:*?/\ 且不可重複。</summary>
    private static string SheetName(string label, HashSet<string> used)
    {
        var cleaned = new string((label ?? string.Empty).Where(ch => ch is not ('[' or ']' or ':' or '*' or '?' or '/' or '\\')).ToArray()).Trim();
        if (cleaned.Length == 0) cleaned = "明細";
        if (cleaned.Length > 28) cleaned = cleaned[..28];
        var candidate = cleaned;
        for (int i = 2; !used.Add(candidate); i++) candidate = $"{cleaned}({i})";
        return candidate;
    }
}

/// <summary>匯出服務：先經 <see cref="SubmissionService"/> 套用存取權（他人紀錄不可見即 404），再產生 PDF / Excel。</summary>
public sealed class SubmissionExportService(
    SubmissionService submissions,
    DfmFileService files,
    ReportTemplateService reportTemplates,
    Infrastructure.Dbcontexts.DFMDbContext db,
    TimeProvider clock,
    IDfmAuditor auditor,
    IOptions<DfmOptions> options,
    ILogger<SubmissionExportService> logger)
{
    /// <summary>同一使用者同時只能執行一個 Excel 匯出（節流，避免連續大量匯出耗盡記憶體）。</summary>
    private static readonly ConcurrentDictionary<string, byte> ExportsInProgress = new(StringComparer.Ordinal);

    private const long MaxSignatureBytes = DfmFileService.MaxSignatureBytes;

    public async Task<Result<DfmExportFile>> PdfAsync(Guid submissionId, DfmActor actor, CancellationToken ct)
    {
        var loaded = await submissions.GetAsync(submissionId, actor, ct).ConfigureAwait(false);
        if (loaded.IsFailure) return Result.Failure<DfmExportFile>(loaded.Error);
        var s = loaded.Value;

        var links = await files.LinksAsync(s.Id, ct).ConfigureAwait(false);
        var names = links.ToDictionary(l => l.Key, l => l.Value.FileName);
        var signatures = await LoadSignaturesAsync(s.Schema, links, ct).ConfigureAwait(false);

        var pdf = SubmissionPdf.Build(s, names, signatures, clock.GetUtcNow(), actor.UserName);
        auditor.Record(DfmAuditActions.ExportPdf, true, actor, "匯出 PDF：{DocumentNo}（{SubmissionId}）", s.DocumentNo, s.Id);
        var stem = string.IsNullOrEmpty(s.DocumentNo) ? $"{s.FormCode}_draft" : s.DocumentNo;
        return Result.Success(new DfmExportFile($"{SafeFileName(stem)}.pdf", "application/pdf", pdf));
    }

    /// <summary>報告版型 Excel：把單筆填寫紀錄填入管理者上傳的 .xlsx 範本（沿用紀錄可見性檢查；草稿不可出報告）。</summary>
    public Task<Result<DfmExportFile>> ReportAsync(Guid submissionId, Guid? templateId, DfmActor actor, CancellationToken ct) =>
        ReportBySelectionAsync(submissionId, new ReportSelection(templateId), actor, ct);

    /// <summary>報告版型 Excel（可指定版本，或重現紀錄送出當時生效的版本）。</summary>
    public async Task<Result<DfmExportFile>> ReportBySelectionAsync(Guid submissionId, ReportSelection selection, DfmActor actor, CancellationToken ct)
    {
        var loaded = await submissions.GetAsync(submissionId, actor, ct).ConfigureAwait(false);
        if (loaded.IsFailure) return Result.Failure<DfmExportFile>(loaded.Error);
        var s = loaded.Value;
        if (s.Status == SubmissionStatus.Draft)
            return Result.Failure<DfmExportFile>(Error.Conflict("DFM.REPORT_DRAFT", "草稿尚未送出，無法產生報告。"));

        var template = await reportTemplates.ResolveAsync(s.FormDefinitionId, selection.TemplateId, ct).ConfigureAwait(false);
        if (template.IsFailure) return Result.Failure<DfmExportFile>(template.Error);
        var content = await reportTemplates.ResolveContentAsync(template.Value, selection, s.SubmittedAtUtc, ct).ConfigureAwait(false);
        if (content.IsFailure) return Result.Failure<DfmExportFile>(content.Error);

        var links = await files.LinksAsync(s.Id, ct).ConfigureAwait(false);
        var names = links.ToDictionary(l => l.Key, l => l.Value.FileName);
        var signatures = await LoadSignaturesAsync(s.Schema, links, ct).ConfigureAwait(false);

        byte[] bytes;
        try
        {
            bytes = ReportTemplateRenderer.Render(content.Value.Content, s, names, signatures, clock.GetUtcNow(), actor.UserName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "[DFM] 套用報告版型失敗：版型 {TemplateId}、紀錄 {SubmissionId}", template.Value.Id, s.Id);
            auditor.Record(DfmAuditActions.ExportReport, false, actor, "報告版型填值失敗：{DocumentNo}（版型 {TemplateId}）", s.DocumentNo, template.Value.Id);
            return Result.Failure<DfmExportFile>(Error.Failure("DFM.REPORT_RENDER_FAILED", "套用報告版型失敗，請確認範本格式。"));
        }

        auditor.Record(DfmAuditActions.ExportReport, true, actor, "匯出報告：{DocumentNo}（{SubmissionId}），版型 {TemplateId} v{Version}", s.DocumentNo, s.Id, template.Value.Id, content.Value.Version);
        var stem = string.IsNullOrEmpty(s.DocumentNo) ? s.FormCode : s.DocumentNo;
        return Result.Success(new DfmExportFile($"{SafeFileName(stem)}_report.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", bytes));
    }

    /// <summary>空白表單 PDF：依目前發佈版 Schema 印出可手寫的紙本（套用與填寫相同的啟用／角色限制）。</summary>
    public async Task<Result<DfmExportFile>> BlankPdfAsync(Guid formId, DfmActor actor, CancellationToken ct)
    {
        var form = await submissions.NewAsync(formId, actor, ct).ConfigureAwait(false);
        if (form.IsFailure) return Result.Failure<DfmExportFile>(form.Error);
        var f = form.Value;

        var pdf = BlankFormPdf.Build(f.Schema, f.FormName, f.FormCode, f.VersionNumber, clock.GetUtcNow(), actor.UserName);
        auditor.Record(DfmAuditActions.ExportBlank, true, actor, "列印空白表單：{FormCode} 第 {Version} 版", f.FormCode, f.VersionNumber);
        return Result.Success(new DfmExportFile($"{SafeFileName(f.FormCode)}_v{f.VersionNumber}_blank.pdf", "application/pdf", pdf));
    }

    /// <summary>依查詢條件匯出（須指定表單；不含草稿；分頁參數忽略，上限 <c>Dfm:MaxExportRows</c> 筆與資料量上限）。</summary>
    public async Task<Result<DfmExportFile>> ExcelAsync(SubmissionSearchRequest request, DfmActor actor, CancellationToken ct)
    {
        if (request.FormDefinitionId is not { } formId || formId == Guid.Empty)
            return Result.Failure<DfmExportFile>(DfmErrors.Validation("請先選擇要匯出的表單。"));
        if (!ExportsInProgress.TryAdd(actor.UserId, 0))
            return Result.Failure<DfmExportFile>(Error.Conflict("DFM.EXPORT_BUSY", "您已有匯出作業進行中，請稍候再試。"));
        try
        {
            return await ExcelCoreAsync(formId, request, actor, ct).ConfigureAwait(false);
        }
        finally
        {
            ExportsInProgress.TryRemove(actor.UserId, out _);
        }
    }

    private async Task<Result<DfmExportFile>> ExcelCoreAsync(Guid formId, SubmissionSearchRequest request, DfmActor actor, CancellationToken ct)
    {
        var loaded = await submissions.LoadForExportAsync(formId, request, actor, options.Value.MaxExportRows, ct).ConfigureAwait(false);
        if (loaded.IsFailure) return Result.Failure<DfmExportFile>(loaded.Error);
        var (def, rows) = loaded.Value;

        var ids = rows.Select(r => r.Submission.Id).ToList();
        var names = new Dictionary<Guid, string>();
        foreach (var chunk in ids.Chunk(1000))
        {
            var part = await db.SubmissionFiles.AsNoTracking().Where(f => chunk.Contains(f.SubmissionId))
                .Select(f => new { f.FileId, f.FileName }).ToListAsync(ct).ConfigureAwait(false);
            foreach (var p in part) names[p.FileId] = p.FileName;
        }

        var now = clock.GetUtcNow();
        var sheets = SubmissionExcelExporter.BuildSheets(def.Name,
            rows.Select(r => new SubmissionExcelExporter.ExportRow(r.Submission, r.Schema, r.Data)).ToList(), names, now, actor.UserName);
        var bytes = await SubmissionExcelExporter.WriteAsync(sheets, ct).ConfigureAwait(false);
        var stamp = now.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
        auditor.Record(DfmAuditActions.ExportExcel, true, actor, "匯出 Excel：表單 {FormCode} 共 {Count} 筆", def.Code, rows.Count);
        return Result.Success(new DfmExportFile($"{SafeFileName(def.Code)}_{stamp}.xlsx",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", bytes));
    }

    /// <summary>讀取簽名圖檔（只取簽名欄位、PNG 內容驗證通過、大小在上限內者）。</summary>
    private async Task<Dictionary<Guid, byte[]>> LoadSignaturesAsync(FormSchema schema, IReadOnlyDictionary<Guid, FormSubmissionFile> links, CancellationToken ct)
    {
        var signatures = new Dictionary<Guid, byte[]>();
        foreach (var link in links.Values.Where(l => string.Equals(l.ContentType, "image/png", StringComparison.OrdinalIgnoreCase) && l.FileSize <= MaxSignatureBytes))
        {
            if (!IsSignatureField(schema, link.FieldKey)) continue;
            if (await files.ReadBytesAsync(link.FileId, MaxSignatureBytes, ct).ConfigureAwait(false) is { } bytes && DfmFileService.IsPng(bytes)) signatures[link.FileId] = bytes;
        }
        return signatures;
    }

    private static bool IsSignatureField(FormSchema schema, string key) =>
        schema.AllFields().Any(f => f.Key == key && f.Component == FieldComponent.Signature)
        || schema.AllFields().Any(f => f.Columns?.Any(c => c.Key == key && c.Component == FieldComponent.Signature) == true);

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return cleaned.Length == 0 ? "export" : cleaned;
    }
}
