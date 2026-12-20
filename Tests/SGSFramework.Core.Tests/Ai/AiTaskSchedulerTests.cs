using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Documents;
using System.Text;
using Xunit;

namespace SGSFramework.Core.Tests.Ai;

public class AiTaskSchedulerTests
{
    [Fact]
    public async Task 單一槽位_釋放後才放行下一個()
    {
        var s = new AiTaskScheduler(new FakeTimeProvider());
        var first = await s.AcquireAsync(AiTaskPriority.Low);
        var second = s.AcquireAsync(AiTaskPriority.Low).AsTask();

        await Task.Delay(50);
        second.IsCompleted.Should().BeFalse();
        s.GetStatus().LowWaiting.Should().Be(1);

        await first.DisposeAsync();
        await using var lease = await second.WaitAsync(TimeSpan.FromSeconds(5));
        s.GetStatus().SlotBusy.Should().BeTrue();
    }

    [Fact]
    public async Task High優先於較早排隊的Low()
    {
        var s = new AiTaskScheduler(new FakeTimeProvider());
        var holder = await s.AcquireAsync(AiTaskPriority.Low);
        var low = s.AcquireAsync(AiTaskPriority.Low).AsTask();
        await Task.Delay(20);
        var high = s.AcquireAsync(AiTaskPriority.High).AsTask();
        await Task.Delay(20);

        await holder.DisposeAsync();
        var highLease = await high.WaitAsync(TimeSpan.FromSeconds(5));
        low.IsCompleted.Should().BeFalse("High 須先取得算力");

        await highLease.DisposeAsync();
        await (await low.WaitAsync(TimeSpan.FromSeconds(5))).DisposeAsync();
    }

    [Fact]
    public async Task TryAcquire逾時回傳null且不殘留等待()
    {
        var time = new FakeTimeProvider();
        var s = new AiTaskScheduler(time);
        await using var holder = await s.AcquireAsync(AiTaskPriority.Low);

        var attempt = s.TryAcquireAsync(TimeSpan.FromSeconds(3)).AsTask();
        await Task.Delay(20);
        time.Advance(TimeSpan.FromSeconds(4));

        (await attempt.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeNull();
        s.GetStatus().HighWaiting.Should().Be(0);
    }

    [Fact]
    public async Task 會議互斥_暫停Low但放行High()
    {
        var s = new AiTaskScheduler(new FakeTimeProvider());
        s.MarkMeetingActive("mtg:1");

        var low = s.AcquireAsync(AiTaskPriority.Low).AsTask();
        await Task.Delay(30);
        low.IsCompleted.Should().BeFalse("會議收音中背景解析須暫停");

        var high = await s.TryAcquireAsync(TimeSpan.Zero);
        high.Should().NotBeNull("互動式推論不受會議互斥影響");
        await high!.DisposeAsync();
        low.IsCompleted.Should().BeFalse();

        s.ClearMeetingActive("mtg:1").Should().BeTrue();
        await (await low.WaitAsync(TimeSpan.FromSeconds(5))).DisposeAsync();
    }

    [Fact]
    public async Task 會議互斥_TTL到期自動釋放()
    {
        var time = new FakeTimeProvider();
        var s = new AiTaskScheduler(time);
        s.MarkMeetingActive("mtg:1");
        var low = s.AcquireAsync(AiTaskPriority.Low).AsTask();
        await Task.Delay(20);

        time.Advance(AiTaskScheduler.DefaultMeetingTtl + TimeSpan.FromSeconds(1));

        await (await low.WaitAsync(TimeSpan.FromSeconds(5))).DisposeAsync();
        s.GetStatus().MeetingActive.Should().BeFalse();
    }

    [Fact]
    public void 解除互斥須鍵值相符_null為強制解除()
    {
        var s = new AiTaskScheduler(new FakeTimeProvider());
        s.MarkMeetingActive("mtg:1");
        s.ClearMeetingActive("mtg:2").Should().BeFalse();
        s.GetStatus().MeetingActive.Should().BeTrue();
        s.ClearMeetingActive(null).Should().BeTrue();
        s.GetStatus().MeetingActive.Should().BeFalse();
    }

    [Fact]
    public async Task 取消等待會移除佇列()
    {
        var s = new AiTaskScheduler(new FakeTimeProvider());
        await using var holder = await s.AcquireAsync(AiTaskPriority.Low);
        using var cts = new CancellationTokenSource();
        var waiting = s.AcquireAsync(AiTaskPriority.Low, cts.Token).AsTask();
        await Task.Delay(20);

        cts.Cancel();

        await FluentActions.Awaiting(() => waiting).Should().ThrowAsync<OperationCanceledException>();
        s.GetStatus().LowWaiting.Should().Be(0);
    }

    [Fact]
    public async Task 租約重複歸還不會多釋放()
    {
        var s = new AiTaskScheduler(new FakeTimeProvider());
        var a = await s.AcquireAsync(AiTaskPriority.Low);
        await a.DisposeAsync();
        var b = await s.AcquireAsync(AiTaskPriority.Low);
        await a.DisposeAsync(); // 重複歸還不得釋放 b 的槽位

        (await s.TryAcquireAsync(TimeSpan.Zero)).Should().BeNull();
        await b.DisposeAsync();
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
