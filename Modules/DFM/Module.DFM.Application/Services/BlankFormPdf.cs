using System.Text.Json.Nodes;
using QuestPDF;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using SGSFramework.DynamicForms.Schema;

namespace SGS.Modules.DFM.Application.Services;

/// <summary>
/// 空白表單 PDF（A4）：把已發佈版本的 Schema 印成可手寫填寫的紙本——文字欄留底線／方框、選項欄列出勾選框、
/// 明細子表印出表頭與空白列、簽名欄留簽名框。供無法上線填寫的現場（離線、稽核、外出）先以紙本記錄。
/// 只依 Schema 產生，不含任何填寫資料。
/// </summary>
public static class BlankFormPdf
{
    private const string FontFamily = "Noto Sans TC";
    private const string FallbackFontFamily = "Microsoft JhengHei";
    private static readonly string HeaderBlue = Colors.Blue.Darken3;
    private const int DefaultBlankRows = 5;
    private const int MaxBlankRows = 20;

    static BlankFormPdf()
    {
        Settings.CheckIfAllTextGlyphsAreAvailable = false;
    }

    public static byte[] Build(FormSchema schema, string formName, string formCode, int versionNumber, DateTimeOffset generatedAt, string generatedBy)
    {
        ArgumentNullException.ThrowIfNull(schema);

        return Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(1.6f, Unit.Centimetre);
            page.DefaultTextStyle(x => x.FontFamily(FontFamily).Fallback(y => y.FontFamily(FallbackFontFamily)).FontSize(10).FontColor(Colors.Grey.Darken4).LineHeight(1.35f));

            page.Header().Column(col =>
            {
                col.Item().Text(formName).FontSize(16).Bold().FontColor(HeaderBlue);
                col.Item().PaddingTop(2).Text($"表單代碼：{formCode}　版本：v{versionNumber}　（空白表單，供紙本填寫）").SemiBold().FontSize(9);
                col.Item().PaddingTop(6).Row(row =>
                {
                    row.RelativeItem().Text("單號：____________________").FontSize(9);
                    row.RelativeItem().Text("填寫人：____________________").FontSize(9);
                    row.RelativeItem().Text("填寫日期：____ 年 ____ 月 ____ 日").FontSize(9);
                });
                col.Item().PaddingTop(4).LineHorizontal(1).LineColor(HeaderBlue);
            });

            page.Content().PaddingVertical(8).Column(col =>
            {
                col.Spacing(8);
                if (!string.IsNullOrWhiteSpace(schema.Description))
                    col.Item().Text(schema.Description).Italic().FontColor(Colors.Grey.Darken2);
                col.Item().Text("＊ 為必填欄位").FontSize(8).FontColor(Colors.Grey.Darken1);

                foreach (var step in schema.Steps)
                {
                    var fields = step.Fields.Where(f => f.HasValue || f.Component == FieldComponent.Label).ToList();
                    if (fields.Count == 0) continue;
                    if (schema.Steps.Count > 1) col.Item().PaddingTop(4).Text(step.Title).FontSize(12).Bold().FontColor(HeaderBlue);
                    foreach (var field in fields) Field(col, field);
                }
            });

            page.Footer().Row(row =>
            {
                row.RelativeItem().Text($"{formCode} v{versionNumber}　{DfmValueText.Time(generatedAt)}（UTC+8）由 {generatedBy} 列印").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                row.AutoItem().Text(t =>
                {
                    t.CurrentPageNumber().FontSize(7.5f);
                    t.Span(" / ").FontSize(7.5f);
                    t.TotalPages().FontSize(7.5f);
                });
            });
        })).GeneratePdf();
    }

    private static string LabelOf(FormFieldBase f) =>
        f is FormField { Rules.Required: JsonValue v } && v.TryGetValue<bool>(out var required) && required ? $"{f.Label} ＊" : f.Label;

    private static void Field(ColumnDescriptor col, FormField field)
    {
        switch (field.Component)
        {
            case FieldComponent.Label:
                col.Item().Text(field.Label).Italic().FontColor(Colors.Grey.Darken2);
                break;
            case FieldComponent.Repeater:
                Repeater(col, field);
                break;
            case FieldComponent.Signature:
                Row(col, field, box => box.Height(60).Border(0.5f).BorderColor(Colors.Grey.Medium));
                break;
            case FieldComponent.TextArea:
                Row(col, field, box => box.Height(64).Border(0.5f).BorderColor(Colors.Grey.Medium));
                break;
            case FieldComponent.FileUpload:
                Row(col, field, box => box.Text("（附件請隨表單另附，並於此註記附件名稱）").FontSize(9).FontColor(Colors.Grey.Darken1));
                break;
            case FieldComponent.Formula:
                Row(col, field, box => box.Text("（系統計算，手寫時請自行計算填入）  ______________").FontColor(Colors.Grey.Darken1));
                break;
            case FieldComponent.Date:
                Row(col, field, box => box.Text("________ 年 ______ 月 ______ 日"));
                break;
            case FieldComponent.DateTime:
                Row(col, field, box => box.Text("________ 年 ____ 月 ____ 日　____ 時 ____ 分"));
                break;
            case FieldComponent.Checkbox:
                Row(col, field, box => box.Text("□ 是　　□ 否"));
                break;
            case FieldComponent.Select:
            case FieldComponent.Radio:
            case FieldComponent.MultiSelect:
                Choices(col, field);
                break;
            default:
                Row(col, field, box => box.BorderBottom(0.5f).BorderColor(Colors.Grey.Medium).MinHeight(18));
                break;
        }
    }

    private static void Row(ColumnDescriptor col, FormField field, Action<IContainer> content)
    {
        col.Item().Row(row =>
        {
            row.ConstantItem(130).Text(LabelOf(field)).SemiBold();
            content(row.RelativeItem());
        });
    }

    private static void Choices(ColumnDescriptor col, FormField field)
    {
        var options = field.Options ?? [];
        var hint = field.Component == FieldComponent.MultiSelect ? "（可複選）" : "（單選）";
        if (options.Count == 0)
        {
            // 動態選項來源（資料來源／選單清單）無法在此展開：留底線供手寫
            Row(col, field, box => box.BorderBottom(0.5f).BorderColor(Colors.Grey.Medium).MinHeight(18));
            return;
        }
        col.Item().Row(row =>
        {
            row.ConstantItem(130).Text(LabelOf(field)).SemiBold();
            row.RelativeItem().Column(c =>
            {
                c.Item().Text(hint).FontSize(8).FontColor(Colors.Grey.Darken1);
                c.Item().Text(string.Join("　", options.Select(o => $"□ {o.Label}")));
            });
        });
    }

    private static void Repeater(ColumnDescriptor col, FormField field)
    {
        var columns = (field.Columns ?? []).Where(c => c.HasValue).ToList();
        col.Item().PaddingTop(2).Text(LabelOf(field)).SemiBold();
        if (columns.Count == 0) return;

        var rows = Math.Clamp(field.MinRows is > 0 ? Math.Max(field.MinRows.Value, DefaultBlankRows) : DefaultBlankRows, 1, MaxBlankRows);
        if (field.MaxRows is > 0) rows = Math.Min(rows, field.MaxRows.Value);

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
                foreach (var c in columns) h.Cell().Element(Head).Text(LabelOf(c));
            });
            for (int i = 0; i < rows; i++)
            {
                t.Cell().Element(Cell).Text((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
                foreach (var _ in columns) t.Cell().Element(Cell).Text(string.Empty);
            }
        });

        static IContainer Head(IContainer x) => x.Background(Colors.Grey.Lighten3).Border(0.5f).BorderColor(Colors.Grey.Lighten1).Padding(3).DefaultTextStyle(s => s.SemiBold().FontSize(9));
        static IContainer Cell(IContainer x) => x.Border(0.5f).BorderColor(Colors.Grey.Lighten2).PaddingVertical(6).PaddingHorizontal(3).MinHeight(22);
    }
}
