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
        // 稳态：测量 = 目标 -16；实际增益 0
        var (target, _) = c.Update(-16, -16, -16, 0.0, 60);
        Assert.InRange(target, -0.1, 0.1);
    }

    [Fact]
    public void ConstantLoudness_TargetMovesTowardDifference()
    {
        var c = New();
        var opts = new GainControllerOptions { TargetLufs = -16 };
        c = new GainController(opts);
        var (target, _) = c.Update(-13, -13, -13, 0.0, 60);   // 大了 3 LU → 压低 -3 dB
        Assert.InRange(target, -3.1, -2.9);
    }

    [Fact]
    public void SlowLayer_ReturnsFullTarget_With_SlowRate()
    {
        // 控制器不限制幅度，只输出目标与允许速率；速率限幅由 GainSmoother 负责
        // 注意：|目标−短时| = 3 ≈ 容差 → 不触发中速层（严格大于才触发）
        var c = New();
        var (target, rate) = c.Update(-13, -13, -13, 0.0, 60);   // 差 3 LU → 目标 -3 dB
        Assert.InRange(target, -3.1, -2.9);
        Assert.Equal(0.3, rate, 3);
    }

    [Fact]
    public void SourceSwitch_RelaxesRateToOneDbPerSec()
    {
        var c = New();
        // 集成基准陈旧（仍是安静视频的 -22），短时已贴近目标 -16：
        // |短时 − 集成| = 6 > 5（源切换），|目标 − 短时| = 0 ≤ 3（不触发中速层）
        c.Update(-16, -22, -22, 0.0, 60);
        double rate = 0;
        for (int t = 0; t < 35; t++)     // 3.5s
        {
            var (_, r) = c.Update(-16, -16, -22, 0.0, 60 + (t + 1) * 0.1);
            rate = r;
        }
        Assert.Equal(1.0, rate, 3);      // 源切换已触发 → 速率放宽到 1 dB/s
    }

    [Fact]
    public void MidLayer_ActsAtTwoDbPerSec_WhenExceedsTolerance()
    {
        var c = New();
        c.Update(-16, -16, -16, 0.0, 60);
        // 短时 -10.5：|目标 − 短时| = 5.5 > 3 → 中速层接管（速率 = MidRateDbPerSec）
        var (_, rate) = c.Update(-10.5, -10.5, -16, 0.0, 60.1);
        Assert.Equal(2.0, rate, 3);
    }

    [Fact]
    public void MidLayer_DoesNotActWithinThreeLouTolerance()
    {
        var c = New();
        c.Update(-16, -16, -16, 0.0, 60);
        // 短时 -16.9（差 0.9 < 3）：中速层不动作，目标仅由慢层（≈0）决定
        var (target, _) = c.Update(-17, -16.5, -16, 0.0, 60.1);
        Assert.InRange(target, -1.5, 1.5);
    }

    [Fact]
    public void PreheatUsesShortTermWithClamp()
    {
        var c = New();
        // 前 30s：集成 NaN，但短时 -6（大 10 LU）→ 只修正 -6 dB 内（clamp）
        var (target, rate) = c.Update(double.NaN, -6, double.NaN, 0.0, 5);
        Assert.InRange(target, -6.6, -5.9 + 0.1);
        Assert.Equal(0.3, rate, 3);
    }

    [Fact]
    public void SilenceResetsIntegratedWindow()
    {
        var c = New();
        c.Update(-16, -16, -16, 0.0, 60);          // 先建立基准
        bool resetFlag = false;
        for (int t = 0; t < 120; t++)          // 12s 静音（>10s）
        {
            c.Update(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity, 0.0, 60 + (t + 1) * 0.1);
            resetFlag |= c.ConsumeSilenceReset();
        }
        Assert.True(resetFlag, "连续 10s 静音应标记一次集成窗口重置");

        var (target, _) = c.Update(-16, -16, -16, 0.0, 72);
        Assert.InRange(target, -1.0, 1.0);     // 恢复后基准短时 -16 → 目标回 0
    }

    [Fact]
    public void ClosedLoop_ConvergesGainToTargetMinusInput()
    {
        // 真实闭环：输入短时 -8 LUFS，输出=输入+增益，控制器测量的是输出。
        // 目标增益必须 = 当前增益 + 误差(target−输出)，稳态收敛到 target−input=−8；
        // 若把误差直接当目标增益（漏加当前），稳态停在半修正 −4，输出比目标高 4 LU。
        var c = New();
        const double input = -8.0;
        double gain = 0;
        for (int t = 0; t < 500; t++)          // 50s（跳过预热期，elapsed 从 60s 起）
        {
            double output = input + gain;
            var (target, _) = c.Update(output, output, output, gain, 60 + (t + 1) * 0.1);
            // 模拟 GainSmoother：20 dB/s 限幅追 target（每 tick 0.1s → 最多 2 dB）
            gain = Math.Max(-15, gain + Math.Clamp(target - gain, -2, 2));
        }
        Assert.InRange(gain, -8.4, -7.6);      // 修复前：-4
    }

    [Fact]
    public void ContentDynamic10Lu_IsNotZoomedByController()
    {
        // 内容固有 10 LU 动态（2s 响 -8 / 3s 静 -18 交替）不应被闭环放大成"忽大忽小"：
        // 目标 -24.4（固定目标）；速率预算 2/2 下额外摆动 ≤ 3 LU。
        var c = new GainController(new GainControllerOptions { TargetLufs = -24.4 });
        double gain = 0;
        var win = new double[30]; int wi = 0;
        double minOut = 1e9, maxOut = -1e9;
        for (int t = 0; t < 1200; t++)
        {
            double input = (t / 20) % 2 == 0 ? -8.0 : -18.0;    // 2s/3s 交替
            double output = input + gain;
            win[wi % win.Length] = output; wi++;
            double st = win.Sum() / win.Length;                  // 短时 ≈ 3s 滑窗
            var (target, rate) = c.Update(st, st, -20.0, gain, 60 + (t + 1) * 0.1);
            gain = Math.Max(-15, gain + Math.Clamp(target - gain, -rate * 0.1, rate * 0.1));
            if (t >= 600)
            {
                if (output < minOut) minOut = output;
                if (output > maxOut) maxOut = output;
            }
        }
        double extra = (maxOut - minOut) - 10.0;   // 内容固有 10 LU
        Assert.True(extra <= 3.0, $"extra swing should be ≤3 LU (content not zoomed), got {extra:F1} (swing {maxOut - minOut:F1})");
    }

    [Fact]
    public void MidLayer_AttackAndRelease_UseSameBudget()
    {
        // 速率预算防极限环（实机"忽大忽小"根因）：攻击与释放同量级（2/2），
        // 不用 20/1 压快放慢 —— 快压会瞬间砸穿压制下限轨，慢放补不回来就变成常驻极限环。
        var c = New();
        c.Update(-16, -16, -16, 0.0, 60);
        // 需要压（diff<0）→ MidRateDbPerSec
        var (_, rAttack) = c.Update(-10.5, -10.5, -16, 0.0, 60.1);
        Assert.Equal(2.0, rAttack, 3);
        // 需要放（diff>0）→ MidReleaseRateDbPerSec（同量级）
        var (_, rRelease) = c.Update(-19.5, -19.5, -16, 0.0, 60.2);
        Assert.Equal(2.0, rRelease, 3);
    }

    [Fact]
    public void QuietContent_BoostsBeyondOldFifteenDbCap()
    {
        var c = new GainController(new GainControllerOptions { PreheatDurationSec = 0 });
        var (target, rate) = c.Update(-60, -60, -60, 0.0, 60.0);
        Assert.InRange(target, 43.9, 44.1);
        Assert.Equal(2.0, rate, 3);
    }

    [Fact]
    public void LoudContent_StillClampedAtMinusFifteenDb()
    {
        var c = new GainController(new GainControllerOptions { PreheatDurationSec = 0 });
        var (target, _) = c.Update(0, 0, 0, 0.0, 60.0);
        Assert.Equal(-15.0, target, 3);
    }

    [Fact]
    public void SilenceGate_StillPreventsBoost()
    {
        var c = new GainController(new GainControllerOptions { PreheatDurationSec = 0 });
        var (target, rate) = c.Update(-80, -80, -80, 0.0, 60.0);
        Assert.Equal(0.0, target, 3);
        Assert.Equal(0.0, rate, 3);
    }

    [Fact]
    public void FrozenHold_LocksTargetAtActualGain()
    {
        var c = New();
        // 短时内容很响（-10），但集成基准在目标 -16：短时波动仍被冻结，速率 0
        var (target, rate) = c.Update(-10, -10, -16.0, 2.0, 100.0, frozenHold: true);
        Assert.Equal(2.0, target, 3);
        Assert.Equal(0.0, rate, 3);
    }

    [Fact]
    public void FrozenHold_StaysFrozen_AfterTargetChange()
    {
        var c = New();
        var (t1, r1) = c.Update(-16, -16, -16, 5.0, 100.0, frozenHold: true);
        Assert.Equal(5.0, t1, 3);
        Assert.Equal(0.0, r1, 3);

        c.SetTargetLufs(-17);
        var (t2, r2) = c.Update(-16, -16, -16, 5.0, 100.1, frozenHold: true);
        Assert.Equal(5.0, t2, 3);
        Assert.Equal(0.0, r2, 3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LargeOutputOvershoot_UsesFastDownRate(bool frozen)
    {
        var c = new GainController(new GainControllerOptions { PreheatDurationSec = 0 });
        var (target, rate) = c.Update(38, 38, -16, 44.0, 60.0, frozenHold: frozen);
        Assert.Equal(-10.0, target, 3);
        Assert.Equal(20.0, rate, 3);
    }

    [Fact]
    public void SmallOutputOvershoot_UsesNormalMidRate()
    {
        var c = new GainController(new GainControllerOptions { PreheatDurationSec = 0 });
        var (_, rate) = c.Update(-10, -10, -16, 0.0, 60.0);
        Assert.Equal(2.0, rate, 3);
    }

    [Fact]
    public void HighGain_SourceNearSilence_StillHolds()
    {
        var c = new GainController(new GainControllerOptions { PreheatDurationSec = 0 });
        var (target, rate) = c.Update(-36, -36, -36, 44.0, 60.0);
        Assert.Equal(44.0, target, 3);
        Assert.Equal(0.0, rate, 3);
    }

    [Fact]
    public void FrozenHold_LiftsWhenIntegratedFarFromTarget()
    {
        var c = new GainController(new GainControllerOptions { PreheatDurationSec = 0 });
        var (target, rate) = c.Update(-46, -46, -46, 10.0, 60.0, frozenHold: true);
        Assert.InRange(target, 39.9, 40.1);
        Assert.Equal(2.0, rate, 3);
    }

    [Fact]
    public void FrozenHold_DoesNotFreeze_WhenIntegratedUnknown()
    {
        var c = new GainController(new GainControllerOptions { PreheatDurationSec = 0 });
        var (target, rate) = c.Update(-46, -46, double.NaN, 10.0, 60.0, frozenHold: true);
        Assert.InRange(target, 39.9, 40.1);
        Assert.Equal(2.0, rate, 3);
    }

    [Fact]
    public void SafetyDown_DuringFrozen_RecoversAfterEvent()
    {
        var c = new GainController(new GainControllerOptions { PreheatDurationSec = 0 });
        var (t1, r1) = c.Update(-2, -2, -16, 34.0, 60.0, frozenHold: true);
        Assert.Equal(20.0, t1, 3);
        Assert.Equal(20.0, r1, 3);

        var (t2, r2) = c.Update(-24, -24, -18.4, 26.0, 60.1, frozenHold: true);
        Assert.Equal(34.0, t2, 3);
        Assert.Equal(2.0, r2, 3);

        var (t3, r3) = c.Update(-16, -16, -16, 34.0, 60.2, frozenHold: true);
        Assert.Equal(34.0, t3, 3);
        Assert.Equal(0.0, r3, 3);
    }
}
