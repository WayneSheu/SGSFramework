using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace SGSFramework.Core.Documents;

/// <summary>文字區塊：<see cref="Ref"/> 為可回查的來源位置（PDF 為 <c>p3</c>、DOCX／文字檔為 <c>para12</c>、表格 <c>tbl2.r3</c>）。</summary>
public sealed record DocumentTextBlock(string Ref, string Text);

/// <summary>萃取結果。<see cref="Truncated"/> 表示超過頁數或字數上限而截斷。</summary>
public sealed record DocumentTextResult(string Format, IReadOnlyList<DocumentTextBlock> Blocks, int PageCount, bool Truncated)
{
    public string FullText => string.Join("\n\n", Blocks.Select(b => b.Text));

    public int CharCount => Blocks.Sum(b => b.Text.Length);
}

/// <summary>文件格式不支援、內容損毀或超過大小上限；訊息可安全顯示給使用者。</summary>
public sealed class DocumentExtractionException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

/// <summary>萃取上限（防範大型檔案與壓縮炸彈耗盡記憶體）。</summary>
public sealed record DocumentExtractionLimits(long MaxBytes = 30 * 1024 * 1024, int MaxPages = 500, int MaxChars = 600_000)
{
    public static DocumentExtractionLimits Default { get; } = new();
}

/// <summary>
/// 需求文件（RFP／規格書）文字萃取（Core 契約）：支援 PDF、DOCX、TXT、MD。只讀不寫、不落地暫存檔；
/// 以檔頭簽章判斷格式（不信任副檔名），超過上限即截斷並標示。
/// </summary>
public interface IDocumentTextExtractor
{
    bool IsSupported(string fileName);

    Task<DocumentTextResult> ExtractAsync(Stream content, string fileName, DocumentExtractionLimits? limits = null, CancellationToken cancellationToken = default);
}

public sealed class DocumentTextExtractor : IDocumentTextExtractor
{
    private static readonly string[] Supported = [".pdf", ".docx", ".txt", ".md"];

    public bool IsSupported(string fileName) =>
        Supported.Contains(Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant(), StringComparer.Ordinal);

    public async Task<DocumentTextResult> ExtractAsync(Stream content, string fileName, DocumentExtractionLimits? limits = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var l = limits ?? DocumentExtractionLimits.Default;
        if (!IsSupported(fileName)) throw new DocumentExtractionException("只支援 PDF、DOCX、TXT、MD 文件。");

        var bytes = await ReadBoundedAsync(content, l.MaxBytes, cancellationToken).ConfigureAwait(false);
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        try
        {
            if (StartsWith(bytes, "%PDF"u8)) return ExtractPdf(bytes, l, cancellationToken);
            if (StartsWith(bytes, "PK"u8))
            {
                if (ext != ".docx") throw new DocumentExtractionException("檔案內容與副檔名不符。");
                return ExtractDocx(bytes, l, cancellationToken);
            }
            if (ext is ".pdf" or ".docx") throw new DocumentExtractionException("檔案內容與副檔名不符。");
            return ExtractText(bytes, ext.TrimStart('.'), l);
        }
        catch (DocumentExtractionException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or OpenXmlPackageException or FormatException
                                       or InvalidOperationException or ArgumentException or UglyToad.PdfPig.Core.PdfDocumentFormatException)
        {
            // PdfPig／OpenXml 對損毀檔案會拋出多種例外；統一轉為可顯示訊息，不回傳內部細節
            throw new DocumentExtractionException("文件內容損毀或格式無法解析。", ex);
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream content, long maxBytes, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > maxBytes) throw new DocumentExtractionException($"文件超過 {maxBytes / 1024 / 1024} MB 上限。");
            ms.Write(buffer, 0, read);
        }
        if (ms.Length == 0) throw new DocumentExtractionException("文件內容為空。");
        return ms.ToArray();
    }

    private static bool StartsWith(byte[] bytes, ReadOnlySpan<byte> magic) => bytes.AsSpan().StartsWith(magic);

    private static DocumentTextResult ExtractPdf(byte[] bytes, DocumentExtractionLimits l, CancellationToken ct)
    {
        using var doc = PdfDocument.Open(bytes);
        var blocks = new List<DocumentTextBlock>();
        var chars = 0;
        var truncated = doc.NumberOfPages > l.MaxPages;
        var pages = Math.Min(doc.NumberOfPages, l.MaxPages);
        for (var i = 1; i <= pages; i++)
        {
            ct.ThrowIfCancellationRequested();
            var text = Normalize(ContentOrderTextExtractor.GetText(doc.GetPage(i)));
            if (text.Length == 0) continue;
            if (!Append(blocks, $"p{i}", text, ref chars, l.MaxChars)) { truncated = true; break; }
        }
        if (blocks.Count == 0) throw new DocumentExtractionException("PDF 沒有可擷取的文字（可能是掃描影像，需先 OCR）。");
        return new DocumentTextResult("pdf", blocks, doc.NumberOfPages, truncated);
    }

    private static DocumentTextResult ExtractDocx(byte[] bytes, DocumentExtractionLimits l, CancellationToken ct)
    {
        using var ms = new MemoryStream(bytes, writable: false);
        using var doc = WordprocessingDocument.Open(ms, false);
        var body = doc.MainDocumentPart?.Document?.Body ?? throw new DocumentExtractionException("DOCX 缺少文件本體。");
        var blocks = new List<DocumentTextBlock>();
        var chars = 0;
        var para = 0;
        var table = 0;
        var truncated = false;
        foreach (var element in body.ChildElements)
        {
            ct.ThrowIfCancellationRequested();
            if (element is Paragraph p)
            {
                para++;
                var text = Normalize(p.InnerText);
                if (text.Length > 0 && !Append(blocks, $"para{para}", text, ref chars, l.MaxChars)) { truncated = true; break; }
            }
            else if (element is Table t)
            {
                table++;
                var row = 0;
                foreach (var tr in t.Elements<TableRow>())
                {
                    row++;
                    var cells = tr.Elements<TableCell>().Select(c => Normalize(c.InnerText)).ToList();
                    var text = string.Join(" | ", cells);
                    if (cells.All(c => c.Length == 0)) continue;
                    if (!Append(blocks, $"tbl{table}.r{row}", text, ref chars, l.MaxChars)) { truncated = true; break; }
                }
                if (truncated) break;
            }
        }
        if (blocks.Count == 0) throw new DocumentExtractionException("DOCX 沒有可擷取的文字。");
        return new DocumentTextResult("docx", blocks, 0, truncated);
    }

    private static DocumentTextResult ExtractText(byte[] bytes, string format, DocumentExtractionLimits l)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new DocumentExtractionException("文字檔必須是 UTF-8 編碼。", ex);
        }
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];

        var blocks = new List<DocumentTextBlock>();
        var chars = 0;
        var truncated = false;
        var paragraphs = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < paragraphs.Length; i++)
        {
            var p = paragraphs[i].Trim();
            if (p.Length == 0) continue;
            if (!Append(blocks, $"para{i + 1}", p, ref chars, l.MaxChars)) { truncated = true; break; }
        }
        if (blocks.Count == 0) throw new DocumentExtractionException("文字檔內容為空。");
        return new DocumentTextResult(format, blocks, 0, truncated);
    }

    private static bool Append(List<DocumentTextBlock> blocks, string reference, string text, ref int chars, int maxChars)
    {
        if (chars >= maxChars) return false;
        if (chars + text.Length > maxChars)
        {
            blocks.Add(new DocumentTextBlock(reference, text[..(maxChars - chars)]));
            chars = maxChars;
            return false;
        }
        blocks.Add(new DocumentTextBlock(reference, text));
        chars += text.Length;
        return true;
    }

    private static string Normalize(string? text) =>
        string.IsNullOrWhiteSpace(text) ? string.Empty : text.Replace("\0", string.Empty, StringComparison.Ordinal).Trim().Normalize(NormalizationForm.FormC);
}
