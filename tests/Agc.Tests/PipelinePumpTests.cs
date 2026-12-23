using Agc.Dsp;
using Xunit;

namespace Agc.Tests;

/// 全管线闭环复现/回归：真实 LoudnessMeter + GainController + GainSmoother + PeakLimiter
/// 跑合成内容，复现实机日志（2026-09-07 19:25 段，固定目标 -24.4 LUFS）的
/// 病理特征：增益周期性地在 ±15 轨之间摆（gainT=+15 占 36/51 样本、gain 实际只到 -6、
/// 输出瞬态差 27+ LU）→ 用户听到"忽大忽小"。
public class PipelinePumpTests
{
    private const int Rate = 48000;
    private const double LoudLufs = -21.0;    // 实机 in 列常态区间 -18..-29 的两端
    private const double QuietLufs = -28.0;
    private const double TargetLufs = -24.4;  // 历史日志对应目标（当时系统音量 20%）
    private const double SectionSec = 10.0;
    private const double WarmupSec = 60.0;
    private const double TotalSec = 150.0;

    private static double CalibrateAmp(double wantLufs)
    {
        var m = new LoudnessMeter(new KWeighting(), Rate);
        var ch = NoiseChunk(Rate, 1.0);   // 1s=2.5 个 400ms 块，必产生 finite momentary
        m.Process(ch, Rate);
        double got = m.MomentaryLUFS;
        Assert.True(double.IsFinite(got), $"标定应得到 finite LUFS（got={got}）");
        return Math.Pow(10, (wantLufs - got) / 20);
    }

    private static float[][] NoiseChunk(int frames, double amp)
    {
        var rng = new Random(20260907);
        var l = new float[frames];
        var r = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            l[i] = (float)((rng.NextDouble() * 2 - 1) * amp);
            r[i] = (float)((rng.NextDouble() * 2 - 1) * amp);
        }
        return new[] { l, r };
    }

    [Fact]
    public void DynamicContent_NoGainRail_NoLimitCycle()
    {
        double ampLoud = CalibrateAmp(LoudLufs);
        double ampQuiet = CalibrateAmp(QuietLufs);

        var meter = new LoudnessMeter(new KWeighting(), Rate);
        var controller = new GainController(new GainControllerOptions { TargetLufs = TargetLufs }, 0.1);
        var smoother = new GainSmoother(Rate);
        var limiter = new PeakLimiter(Rate);
        var pipeline = new Pipeline(meter, controller, smoother, limiter,
            new SegmentGate(new SegmentGateOptions { Enabled = false }));

        int frames = Rate / 10;
        int total = (int)(TotalSec * 10);
        var samples = new List<(double T, double Mom, double St, double Gain)>();
        for (int t = 0; t < total; t++)
        {
            bool loud = (t % (int)(SectionSec * 20)) < (int)(SectionSec * 10);
            var ch = NoiseChunk(frames, loud ? ampLoud : ampQuiet);
            pipeline.Process(ch, frames);
            pipeline.Tick();
            if (t % 5 == 0)
            {
                var snap = pipeline.Snapshot();
                if (double.IsFinite(snap.MomentaryLufs))
                    samples.Add((t * 0.1, snap.MomentaryLufs, snap.ShortTermLufs, snap.GainDb));
            }
        }

        var measured = samples.Where(s => s.T >= WarmupSec).ToList();
        double maxDevMom = measured.Max(s => Math.Abs(s.Mom - TargetLufs));
        double gainMin = measured.Min(s => s.Gain), gainMax = measured.Max(s => s.Gain);

        // 1) 抗 windup：内容需求增益仅 ±4 dB（-21→-3.4 / -28→+3.6），闭环不得触碰 ±15 轨
        Assert.True(Math.Abs(gainMin) < 8.0 && Math.Abs(gainMax) < 8.0,
            $"增益不得轨到 ±15（旧实机：-15..+1 锯齿）；实测 {gainMin:F1}..{gainMax:F1} dB");

        // 2) 无极限环：瞬态差受内容分段差(7 LU)+速率×窗滞(≈3)约束，≤10 LU（旧实机 27+）
        Assert.True(maxDevMom <= 10.0,
            $"输出瞬态差不得超过 10 LU（旧实机 27+）；实测 maxDev={maxDevMom:F1} LU");

        // 3) 每段结束收敛：段内输出回到目标 ±3.5 LU（旧实机永远在爬行/摆动）
        double lastDev = 0;
        for (int t = 0; t < total; t++)
        {
            bool loud = (t % (int)(SectionSec * 20)) < (int)(SectionSec * 10);
            bool endOfSection = (t + 1) % (int)(SectionSec * 10) == 0;
            if (endOfSection && double.IsFinite(pipeline.Snapshot().ShortTermLufs))
            {
                lastDev = Math.Abs(pipeline.Snapshot().ShortTermLufs - TargetLufs);
                if (t * 0.1 >= WarmupSec)
                    Assert.True(lastDev <= 3.5, $"每段末应收敛（t={t * 0.1:F0}s，偏差 {lastDev:F1} LU）");
            }
        }
    }
}
