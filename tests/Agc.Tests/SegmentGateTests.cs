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
        int n = (int)Math.Round(seconds / TickSec);  // Round 而非截断：非整倍数秒不留偏差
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
        Run(g, Loud, 0.5);                             // 恢复有声并持续过 400ms 确认窗 → 新段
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
        Run(g, -50.0, 0.5);                            // 越过 -55 起始线并持续过 400ms 确认窗
        Assert.Equal(SegmentState.Active, g.State);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(3.0)]                                  // 设置范围下界（设计 §7.1 N 值边界）
    [InlineData(60.0)]                                 // 设置范围上界（设计 §7.1 N 值边界）
    public void SilenceExactlyGapSec_Arms(double gapSec)
    {
        // 恰等边界：静音累计恰好 N 秒即应转移（浮点累加不得欠 1 tick）
        var g = NewGate(gapSec: gapSec);
        Run(g, Quiet, gapSec);
        Assert.Equal(SegmentState.Armed, g.State);     // Listening → Armed 恰等边界
        g.Reset();
        Run(g, Loud, 6.0);
        Assert.Equal(SegmentState.Frozen, g.State);
        Run(g, Quiet, gapSec);
        Assert.Equal(SegmentState.Armed, g.State);     // Frozen → Armed 恰等边界同样成立
    }

    [Fact]
    public void HeadExactlyWindowSec_Freezes()
    {
        // 恰等边界：段头有声累计恰好 T=5s 即冻结（StartupSound 前序 0.3s 偷跑了 0.2s head，
        // 恰等语义由本例钉住）
        var g = NewGate();
        g.Tick(Loud);                                  // 进 Active，head 从此刻起算
        Run(g, Loud, 5.0);
        Assert.Equal(SegmentState.Frozen, g.State);
    }

    [Fact]
    public void NanTick_CountsAsSilence()
    {
        // NaN = 无声（有意与 GainController 的 NaN 语义相反，理由见 SegmentGate.Tick 注释）：
        // 计量预热期 LoudnessMeter 输出 NaN，门应照常累计静音
        var g = NewGate(gapSec: 1.0);
        Run(g, Loud, 6.0);
        Assert.Equal(SegmentState.Frozen, g.State);
        Run(g, double.NaN, 1.5);
        Assert.Equal(SegmentState.Armed, g.State);
    }

    [Fact]
    public void DisabledGate_StaysListeningAndIgnoresEverything()
    {
        var g = NewGate();
        g.Options.Enabled = false;
        Run(g, Loud, 6.0);                             // 旁路（A/B 实时模式入口）：不做段判定
        Assert.Equal(SegmentState.Listening, g.State);
        Run(g, Quiet, 2.0);                            // 静音越过 gapSec 也不进 Armed
        Assert.Equal(SegmentState.Listening, g.State);
        Assert.False(g.ConsumeSegmentStart(), "旁路不产生段开始标记");
    }

    [Fact]
    public void ActiveToArmed_ClearsUnconsumedSegmentStart()
    {
        // 回归锚：Active→Armed 直连（未经 Frozen、也未提前消费）同样清 _startPending，
        // 否则陈旧标记会被误读成“又开始了一个新段”
        var g = NewGate(gapSec: 1.0);
        Run(g, Loud, 0.3);                             // Listening → Active，标记留下未消费
        Run(g, Quiet, 1.5);                            // 静音 ≥ gapSec → Active→Armed 直连
        Assert.Equal(SegmentState.Armed, g.State);
        Assert.False(g.ConsumeSegmentStart(), "Active→Armed 离开时未消费标记应失效");
    }

    [Fact]
    public void Armed_TransientOnset_StaysArmed()
    {
        // 起始确认防抖（设计 §3.1「回差持续 400ms」）：瞬态越线（通知音/系统音效）不判新段，
        // 且确认计数不得跨瞬态拼接出 400ms
        var g = NewGate(gapSec: 1.0);
        Run(g, Loud, 6.0);
        Run(g, Quiet, 1.5);
        Assert.Equal(SegmentState.Armed, g.State);
        Run(g, Loud, 0.2);                             // 1~2 拍瞬态越线
        Assert.Equal(SegmentState.Armed, g.State);
        g.Tick(Quiet);                                 // 瞬态结束 → 确认清零
        Run(g, Loud, 0.3);                             // 再 3 拍：不得与前 2 拍拼成 0.5s
        Assert.Equal(SegmentState.Armed, g.State);
        Assert.False(g.ConsumeSegmentStart(), "瞬态不产生段开始标记");
    }

    [Fact]
    public void Armed_SustainedOnset_ConfirmsAfter400ms()
    {
        var g = NewGate(gapSec: 1.0);
        Run(g, Loud, 6.0);
        Run(g, Quiet, 1.5);
        Assert.Equal(SegmentState.Armed, g.State);
        Run(g, Loud, 0.3);                             // 确认窗未满（< 400ms）不触发
        Assert.Equal(SegmentState.Armed, g.State);
        Run(g, Loud, 0.2);                             // 持续越线累计 0.5s（≥ 400ms）→ 新段
        Assert.Equal(SegmentState.Active, g.State);
        Assert.True(g.ConsumeSegmentStart());
    }

    [Fact]
    public void BoundaryEvent_FromFrozen_OpensNewSegment()
    {
        var g = NewGate();
        Run(g, Loud, 6.0);
        Assert.Equal(SegmentState.Frozen, g.State);
        g.NotifyBoundary(SegmentBoundarySource.Smtc);
        g.Tick(Loud);
        Assert.Equal(SegmentState.Active, g.State);
        Assert.True(g.ConsumeSegmentStart());
    }

    [Fact]
    public void BoundaryEvent_Burst_CollapsesToOneSegmentStart()
    {
        var g = NewGate();
        g.NotifyBoundary(SegmentBoundarySource.Smtc);
        g.NotifyBoundary(SegmentBoundarySource.Smtc);
        g.NotifyBoundary(SegmentBoundarySource.AudioSession);
        g.Tick(Loud);
        Assert.True(g.ConsumeSegmentStart());
        Run(g, Loud, 0.5);
        Assert.False(g.ConsumeSegmentStart(), "多次触发应合并为一次段开始");
    }

    [Fact]
    public void BoundaryEvent_DuringActive_RestartsHeadWindow()
    {
        var g = NewGate();
        Run(g, Loud, 3.0);                             // 活跃期内（head 2.9s < 5s）
        Assert.Equal(SegmentState.Active, g.State);
        g.NotifyBoundary(SegmentBoundarySource.AudioSession);
        g.Tick(Loud);                                  // 重开活跃期
        Assert.True(g.ConsumeSegmentStart());
        Run(g, Loud, 5.0);                             // 从头再数 5s 才冻结
        Assert.Equal(SegmentState.Frozen, g.State);
    }

    [Fact]
    public void DisabledSource_IsIgnored()
    {
        var g = NewGate();
        g.Options.UseSmtc = false;
        g.Options.UseSessionEvents = false;
        Run(g, Loud, 6.0);
        Assert.Equal(SegmentState.Frozen, g.State);
        g.NotifyBoundary(SegmentBoundarySource.Smtc);
        g.NotifyBoundary(SegmentBoundarySource.AudioSession);
        Run(g, Loud, 0.5);
        Assert.Equal(SegmentState.Frozen, g.State);
        Assert.False(g.ConsumeSegmentStart());
    }

    [Fact]
    // 方法名与既有 DisabledGate_StaysListeningAndIgnoresEverything（旁路语义锚）重名会撞 CS0111，
    // 仅给本例改名以作区分（计划该测试在 Task 1 审查落地同名测试之前编写）；用例体逐字保留。
    public void DisabledGate_StaysListeningAndIgnoresBoundaryEvents()
    {
        var g = NewGate();
        g.Options.Enabled = false;
        g.NotifyBoundary(SegmentBoundarySource.Smtc);
        Run(g, Loud, 3.0);
        Assert.Equal(SegmentState.Listening, g.State);
        Assert.False(g.ConsumeSegmentStart());
    }

    [Fact]
    public void BoundaryEvent_FromArmed_SkipsOnsetConfirm()
    {
        // 设计 §3.1「任意状态均不经 Armed 直接触发 Active」：边界事件豁免 400ms 起始确认，
        // 单拍即开段（喂静音是更严口径：不需“恢复有声”条件）
        var g = NewGate(gapSec: 1.0);
        Run(g, Loud, 6.0);
        Run(g, Quiet, 1.5);
        Assert.Equal(SegmentState.Armed, g.State);
        g.NotifyBoundary(SegmentBoundarySource.AudioSession);
        g.Tick(Quiet);
        Assert.Equal(SegmentState.Active, g.State);
        Assert.True(g.ConsumeSegmentStart());
    }

    [Fact]
    public void DisabledSmtcSource_FiltersOnlySmtc()
    {
        // 按来源过滤的区分性锚：UseSmtc 只关②、不得串门到③
        var g = NewGate();
        g.Options.UseSmtc = false;
        Run(g, Loud, 6.0);
        Assert.Equal(SegmentState.Frozen, g.State);
        g.NotifyBoundary(SegmentBoundarySource.Smtc);
        g.Tick(Loud);
        Assert.Equal(SegmentState.Frozen, g.State);    // ②被关：忽略
        Assert.False(g.ConsumeSegmentStart());
        g.NotifyBoundary(SegmentBoundarySource.AudioSession);
        g.Tick(Loud);
        Assert.Equal(SegmentState.Active, g.State);    // ③仍开：照常开新段
        Assert.True(g.ConsumeSegmentStart());
    }

    [Fact]
    public void DisabledSessionEventsSource_FiltersOnlyAudioSession()
    {
        // 对称锚：UseSessionEvents 只关③、不得串门到②
        var g = NewGate();
        g.Options.UseSessionEvents = false;
        Run(g, Loud, 6.0);
        Assert.Equal(SegmentState.Frozen, g.State);
        g.NotifyBoundary(SegmentBoundarySource.AudioSession);
        g.Tick(Loud);
        Assert.Equal(SegmentState.Frozen, g.State);    // ③被关：忽略
        Assert.False(g.ConsumeSegmentStart());
        g.NotifyBoundary(SegmentBoundarySource.Smtc);
        g.Tick(Loud);
        Assert.Equal(SegmentState.Active, g.State);    // ②仍开：照常开新段
        Assert.True(g.ConsumeSegmentStart());
    }

    [Fact]
    public void Ctor_NullOptions_Throws()
    {
        // 构造校验（Task 1 审查 Minor）：options 非 null——空引用只能在首次 Tick 才炸，须在构造即拦
        Assert.Throws<ArgumentOutOfRangeException>(() => new SegmentGate(null!, TickSec));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.1)]
    public void Ctor_NonPositiveTickPeriod_Throws(double tickSec)
    {
        // 构造校验（Task 1 审查 Minor）：tickPeriodSec > 0——0/负节拍让静音/段头计时累加失效
        Assert.Throws<ArgumentOutOfRangeException>(() => new SegmentGate(new SegmentGateOptions(), tickSec));
    }
}
