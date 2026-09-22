using Agc.Dsp;
using Xunit;

namespace Agc.Tests;

public class SegmentGateTests
{
    private const double TickSec = 0.1;
    private const double Loud = -20.0;                 // 远高于门限 -60 且越过起始线 -55
    private const double Quiet = double.NegativeInfinity;

    private static SegmentGate NewGate(double gapSec = 1.0)
        => new(new SegmentGateOptions { SilenceGapSec = gapSec }, TickSec);

    private static void Run(SegmentGate g, double lufs, double seconds)
    {
        int n = (int)(seconds / TickSec);
        for (int i = 0; i < n; i++) g.Tick(lufs);
    }

    [Fact]
    public void StartupSound_EntersActiveThenFreezesAfterHeadWindow()
    {
        var g = NewGate();
        Assert.Equal(SegmentState.Listening, g.State);
        Run(g, Loud, 0.3);
        Assert.Equal(SegmentState.Active, g.State);
        Assert.True(g.ConsumeSegmentStart(), "段开始应产生一次性消费标记");
        Assert.False(g.ConsumeSegmentStart(), "消费一次即清");
        Run(g, Loud, 5.0);                             // 段头活跃期 5s
        Assert.Equal(SegmentState.Frozen, g.State);
    }

    [Fact]
    public void LongSilenceThenOnset_StartsNewSegment()
    {
        var g = NewGate(gapSec: 1.0);
        Run(g, Loud, 6.0);
        Assert.Equal(SegmentState.Frozen, g.State);
        Run(g, Quiet, 1.5);                            // 静音 ≥ 1s
        Assert.Equal(SegmentState.Armed, g.State);
        Assert.False(g.ConsumeSegmentStart());
        Run(g, Loud, 0.2);                             // 恢复有声 → 新段
        Assert.Equal(SegmentState.Active, g.State);
        Assert.True(g.ConsumeSegmentStart());
    }

    [Fact]
    public void ShortGap_DoesNotStartNewSegment()
    {
        var g = NewGate(gapSec: 1.0);
        Run(g, Loud, 6.0);
        Assert.Equal(SegmentState.Frozen, g.State);
        Run(g, Quiet, 0.5);                            // 短于 N 的间歇（对白换气）
        Run(g, Loud, 0.2);
        Assert.Equal(SegmentState.Frozen, g.State);    // 仍冻结，不重调
        Assert.False(g.ConsumeSegmentStart());
    }

    [Fact]
    public void Armed_RequiresOnsetMarginToStart()
    {
        var g = NewGate(gapSec: 1.0);
        Run(g, Loud, 6.0);
        Run(g, Quiet, 1.5);
        Assert.Equal(SegmentState.Armed, g.State);
        Run(g, -58.0, 1.0);                            // 回差带内（-60 ~ -55）：不算恢复
        Assert.Equal(SegmentState.Armed, g.State);
        Run(g, -50.0, 0.2);                            // 越过 -55 起始线
        Assert.Equal(SegmentState.Active, g.State);
    }
}
