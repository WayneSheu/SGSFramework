using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using SGS.Modules.AIC.Application.Services;
using SGSFramework.Core.Ai;
using Xunit;

namespace SGS.Modules.AIC.Tests;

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
