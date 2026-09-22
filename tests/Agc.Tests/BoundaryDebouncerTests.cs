using Agc.Audio;
using Xunit;

namespace Agc.Tests;

public class BoundaryDebouncerTests
{
    [Fact]
    public async Task BurstOfTriggers_FiresOnce()
    {
        int fired = 0;
        using var d = new BoundaryDebouncer(TimeSpan.FromMilliseconds(80), () => Interlocked.Increment(ref fired));
        for (int i = 0; i < 5; i++)
        {
            d.Trigger();
            await Task.Delay(15);
        }
        await Task.Delay(400);
        Assert.Equal(1, fired);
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
    }
}
