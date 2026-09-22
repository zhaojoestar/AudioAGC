using Agc.Audio;
using Xunit;

namespace Agc.Tests;

public class BoundaryDebouncerTests
{
    [Fact]
    public async Task BurstOfTriggers_FiresOnce()
    {
        int fired = 0;
        // 窗口/间距 ≈ 200/15 ≈ 13×（时序测试口径 ≥10×）：任一间距被调度拉长到 >窗口才可能
        // 把突发切成两段；fire 等待用条件轮询 + 慷慨上限，防池线程饥饿把回调压过固定等待界
        // 造成偶发红（真实时序测试的固有余量，勿改回固定 Task.Delay 后即断言）。
        using var d = new BoundaryDebouncer(TimeSpan.FromMilliseconds(200), () => Interlocked.Increment(ref fired));
        for (int i = 0; i < 5; i++)
        {
            d.Trigger();
            await Task.Delay(15);
        }
        long deadline = Environment.TickCount64 + 5000;
        while (fired == 0 && Environment.TickCount64 < deadline)
            await Task.Delay(10);
        Assert.Equal(1, fired);
        // 稳定观察：远超窗口后仍只有一次 fire（验证 5 次触发合并为一次，而非逐个发出）
        await Task.Delay(500);
        Assert.Equal(1, fired);
    }

    [Fact]
    public void Constructor_RejectsNegativeWindow()
    {
        // 负窗口构造即拒绝（错误在现场报出），含 -1ms（Timer 语义为 Infinite，永不触发）
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new BoundaryDebouncer(TimeSpan.FromMilliseconds(-2), () => { }));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new BoundaryDebouncer(Timeout.InfiniteTimeSpan, () => { }));
    }

    [Fact]
    public async Task SeparateBursts_FireTwice()
    {
        int fired = 0;
        using var d = new BoundaryDebouncer(TimeSpan.FromMilliseconds(50), () => Interlocked.Increment(ref fired));
        d.Trigger();
        await Task.Delay(300);
        d.Trigger();
        await Task.Delay(300);
        Assert.Equal(2, fired);
    }

    [Fact]
    public void SmtcHeuristics_TitleChangeNeedsKnownPrevious()
    {
        Assert.False(SmtcHeuristics.IsTitleChange("", "A"));     // 首个标题只做基线
        Assert.False(SmtcHeuristics.IsTitleChange("A", "A"));
        Assert.True(SmtcHeuristics.IsTitleChange("A", "B"));
    }

    [Fact]
    public void SmtcHeuristics_PositionJumpBack_RequiresMeaningfulLastPosition()
    {
        Assert.False(SmtcHeuristics.IsPositionJumpBack(TimeSpan.Zero, TimeSpan.Zero));
        Assert.False(SmtcHeuristics.IsPositionJumpBack(TimeSpan.FromSeconds(3), TimeSpan.Zero));
        Assert.True(SmtcHeuristics.IsPositionJumpBack(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(5)));

        // 边界/反例钉死（口径：基线 ≥5s、回跳严格 >5s，恰好 5s 不算）
        Assert.False(SmtcHeuristics.IsPositionJumpBack(TimeSpan.FromSeconds(5), TimeSpan.Zero));                    // 恰好 5.000s 基线 + 恰好回跳 5.000s：不算
        Assert.False(SmtcHeuristics.IsPositionJumpBack(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5)));         // 恰好回跳 5.000s：不算
        Assert.True(SmtcHeuristics.IsPositionJumpBack(TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(4999)));  // 回跳 5.001s（刚过门槛）：算
        Assert.False(SmtcHeuristics.IsPositionJumpBack(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(70)));        // 反例：位置前进（前跳）不算
    }
}
