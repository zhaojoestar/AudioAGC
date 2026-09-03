using Agc.Dsp;
using Xunit;

namespace Agc.Tests;

public class GainControllerTests
{
    private static GainController New() => new GainController(new GainControllerOptions());

    [Fact]
    public void ConstantLoudness_SetsTargetToZero()
    {
        var c = New();
        // 稳态：测量 = 目标 -16
        var (target, _) = c.Update(-16, -16, -16, 60);
        Assert.InRange(target, -0.1, 0.1);
    }

    [Fact]
    public void ConstantLoudness_TargetMovesTowardDifference()
    {
        var c = New();
        var opts = new GainControllerOptions { TargetLufs = -16 };
        c = new GainController(opts);
        var (target, _) = c.Update(-13, -13, -13, 60);   // 大了 3 LU → 压低 -3 dB
        Assert.InRange(target, -3.1, -2.9);
    }

    [Fact]
    public void SlowLayer_ReturnsFullTarget_With_SlowRate()
    {
        // 控制器不限制幅度，只输出目标与允许速率；速率限幅由 GainSmoother 负责
        // 注意：|目标−短时| = 3 ≈ 容差 → 不触发中速层（严格大于才触发）
        var c = New();
        var (target, rate) = c.Update(-13, -13, -13, 60);   // 差 3 LU → 目标 -3 dB
        Assert.InRange(target, -3.1, -2.9);
        Assert.Equal(0.3, rate, 3);
    }

    [Fact]
    public void SourceSwitch_RelaxesRateToOneDbPerSec()
    {
        var c = New();
        // 集成基准陈旧（仍是安静视频的 -22），短时已贴近目标 -16：
        // |短时 − 集成| = 6 > 5（源切换），|目标 − 短时| = 0 ≤ 3（不触发中速层）
        c.Update(-16, -22, -22, 60);
        double rate = 0;
        for (int t = 0; t < 35; t++)     // 3.5s
        {
            var (_, r) = c.Update(-16, -16, -22, 60 + (t + 1) * 0.1);
            rate = r;
        }
        Assert.Equal(1.0, rate, 3);      // 源切换已触发 → 速率放宽到 1 dB/s
    }

    [Fact]
    public void MidLayer_ActsAtTwentyDbPerSec_WhenExceedsTolerance()
    {
        var c = New();
        c.Update(-16, -16, -16, 60);
        // 短时 -10.5：|目标 − 短时| = 5.5 > 3 → 中速层接管，以 20 dB/s 上限回正
        var (_, rate) = c.Update(-10.5, -10.5, -16, 60.1);
        Assert.Equal(20.0, rate, 3);
    }

    [Fact]
    public void MidLayer_DoesNotActWithinThreeLouTolerance()
    {
        var c = New();
        c.Update(-16, -16, -16, 60);
        // 短时 -16.9（差 0.9 < 3）：中速层不动作，目标仅由慢层（≈0）决定
        var (target, _) = c.Update(-17, -16.5, -16, 60.1);
        Assert.InRange(target, -1.5, 1.5);
    }

    [Fact]
    public void PreheatUsesShortTermWithClamp()
    {
        var c = New();
        // 前 30s：集成 NaN，但短时 -6（大 10 LU）→ 只修正 -6 dB 内（clamp）
        var (target, rate) = c.Update(double.NaN, -6, double.NaN, 5);
        Assert.InRange(target, -6.6, -5.9 + 0.1);
        Assert.Equal(0.3, rate, 3);
    }

    [Fact]
    public void SilenceResetsIntegratedWindow()
    {
        var c = New();
        c.Update(-16, -16, -16, 60);          // 先建立基准
        bool resetFlag = false;
        for (int t = 0; t < 120; t++)          // 12s 静音（>10s）
        {
            c.Update(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity, 60 + (t + 1) * 0.1);
            resetFlag |= c.ConsumeSilenceReset();
        }
        Assert.True(resetFlag, "连续 10s 静音应标记一次集成窗口重置");

        var (target, _) = c.Update(-16, -16, -16, 72);
        Assert.InRange(target, -1.0, 1.0);     // 恢复后基准短时 -16 → 目标回 0
    }

    [Fact]
    public void PositiveClamp_SaturatesFlagsAfterFiveMinutes()
    {
        var c = New();
        c.Update(-16, -16, -16, 60);
        // 测量一直 -32 → 需要 +16 > +15 钳位
        for (int t = 0; t < 5 * 60 * 10; t++)
            c.Update(-32, -32, -32, 60 + (t + 1) * 0.1);
        Assert.True(c.AtPositiveClamp);
    }
}
