using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using FluentAssertions;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Documents;
using System.Text;
using Xunit;

namespace SGSFramework.Core.Tests.Ai;

public class BasicAiTaskSchedulerTests
{
    private readonly BasicAiTaskScheduler _sut = new();

    [Fact]
    public async Task 單一槽位_釋放後才放行下一個()
    {
        var first = await _sut.AcquireAsync(AiTaskPriority.Low);
        var second = _sut.AcquireAsync(AiTaskPriority.High).AsTask();

        await Task.Delay(50);
        second.IsCompleted.Should().BeFalse();
        _sut.GetStatus().Should().Be(new AiSchedulerStatus(true, AiTaskPriority.Low, 1, 0, false, null, null));

        await first.DisposeAsync();
        await (await second.WaitAsync(TimeSpan.FromSeconds(5))).DisposeAsync();
        _sut.GetStatus().Should().Be(new AiSchedulerStatus(false, null, 0, 0, false, null, null));
    }

    [Fact]
    public async Task 逾時回傳null_取消拋例外_皆不殘留等待()
    {
        await using var holder = await _sut.AcquireAsync(AiTaskPriority.Low);
        (await _sut.TryAcquireAsync(TimeSpan.Zero)).Should().BeNull();
        (await _sut.TryAcquireAsync(TimeSpan.FromMilliseconds(30))).Should().BeNull();

        using var cts = new CancellationTokenSource();
        var waiting = _sut.AcquireAsync(AiTaskPriority.Low, cts.Token).AsTask();
        cts.Cancel();
        await FluentActions.Awaiting(() => waiting).Should().ThrowAsync<OperationCanceledException>();

        var status = _sut.GetStatus();
        (status.HighWaiting + status.LowWaiting).Should().Be(0);
    }

    [Fact]
    public async Task 租約重複歸還不會多釋放()
    {
        var a = await _sut.AcquireAsync(AiTaskPriority.Low);
        await a.DisposeAsync();
        await using var b = await _sut.AcquireAsync(AiTaskPriority.Low);
        await a.DisposeAsync();
        (await _sut.TryAcquireAsync(TimeSpan.Zero)).Should().BeNull();
    }

    [Fact]
    public async Task 不支援會議互斥_背景作業照常放行()
    {
        _sut.MarkMeetingActive("mtg:1");
        _sut.GetStatus().MeetingActive.Should().BeFalse();
        _sut.ClearMeetingActive(null).Should().BeFalse();
        await using var lease = await _sut.AcquireAsync(AiTaskPriority.Low).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    }
}

public class DocumentTextExtractorTests
{
    private readonly DocumentTextExtractor _sut = new();

    [Fact]
    public async Task 文字檔依段落切塊並編號()
    {
        var bytes = Encoding.UTF8.GetBytes("\uFEFF第一段需求\r\n\r\n第二段需求\n\n\n第三段");
        var r = await _sut.ExtractAsync(new MemoryStream(bytes), "rfp.md");

        r.Format.Should().Be("md");
        r.Blocks.Select(b => b.Ref).Should().Equal("para1", "para2", "para3");
        r.Blocks[0].Text.Should().Be("第一段需求");
    }

    [Fact]
    public async Task Docx擷取段落與表格()
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.Document = new Document(new Body(
                new Paragraph(new Run(new Text("系統須支援單一登入"))),
                new Table(new TableRow(
                    new TableCell(new Paragraph(new Run(new Text("編號")))),
                    new TableCell(new Paragraph(new Run(new Text("需求"))))))));
        }
        ms.Position = 0;

        var r = await _sut.ExtractAsync(ms, "spec.docx");

        r.Blocks.Should().HaveCount(2);
        r.Blocks[0].Should().Be(new DocumentTextBlock("para1", "系統須支援單一登入"));
        r.Blocks[1].Should().Be(new DocumentTextBlock("tbl1.r1", "編號 | 需求"));
    }

    [Fact]
    public async Task 內容與副檔名不符拒絕() =>
        await FluentActions.Awaiting(() => _sut.ExtractAsync(new MemoryStream(Encoding.UTF8.GetBytes("plain")), "fake.pdf"))
            .Should().ThrowAsync<DocumentExtractionException>();

    [Fact]
    public async Task 不支援格式與超過大小拒絕()
    {
        await FluentActions.Awaiting(() => _sut.ExtractAsync(new MemoryStream([1, 2]), "a.exe"))
            .Should().ThrowAsync<DocumentExtractionException>();
        await FluentActions.Awaiting(() => _sut.ExtractAsync(new MemoryStream(new byte[2048]), "a.txt", new DocumentExtractionLimits(MaxBytes: 1024)))
            .Should().ThrowAsync<DocumentExtractionException>();
    }

    [Fact]
    public async Task 超過字數上限截斷並標示()
    {
        var r = await _sut.ExtractAsync(new MemoryStream(Encoding.UTF8.GetBytes(new string('需', 50) + "\n\n" + new string('求', 50))), "a.txt",
            new DocumentExtractionLimits(MaxChars: 60));
        r.Truncated.Should().BeTrue();
        r.CharCount.Should().Be(60);
    }

    [Fact]
    public async Task 非UTF8文字檔拒絕() =>
        await FluentActions.Awaiting(() => _sut.ExtractAsync(new MemoryStream([0xC3, 0x28, 0xA0]), "a.txt"))
            .Should().ThrowAsync<DocumentExtractionException>();
}
