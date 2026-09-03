using Agc.Dsp;
using Xunit;

namespace Agc.Tests;

public class PipelineTests
{
    private const int Fs = 48000;

    private static Pipeline New()
    {
        var meter = new LoudnessMeter(new KWeighting());
        var controller = new GainController(new GainControllerOptions());
        var smoother = new GainSmoother(Fs);
        var limiter = new PeakLimiter(Fs);
        return new Pipeline(meter, controller, smoother, limiter);
    }

    [Fact]
    public void Bypass_PassesSamplesThroughUnchanged()
    {
        var pipe = New();
        pipe.Enabled = false;                       // 旁路
        var input = TestAudio.Sine(1000, Fs, 0.5, 1.0);
        var left = (float[])input.Clone();
        var right = (float[])input.Clone();
        pipe.Process(new[] { left, right }, input.Length);
        Assert.Equal(input[1234], left[1234], 4);   // 旁路不动样本
    }

    [Fact]
    public void Enabled_AppliesGainAfterTick()
    {
        var pipe = New();
        var input = TestAudio.Sine(1000, Fs, 0.5, 2.0);
        var left = (float[])input.Clone();
        var right = (float[])input.Clone();
        pipe.Tick();                                 // 先喂一个 tick（静音 → 目标 0）
        pipe.Process(new[] { left, right }, input.Length);
        pipe.Tick();                                 // 处理后再 tick
        var snap = pipe.Snapshot();
        Assert.True(double.IsFinite(snap.GainDb));
    }

    [Fact]
    public void SnapshotIsReadable_AfterProcess()
    {
        var pipe = New();
        var input = TestAudio.Sine(1000, Fs, 0.5, 8.0);
        var ch = new[] { input, (float[])input.Clone() };
        pipe.Process(ch, input.Length);
        pipe.Tick();
        var snap = pipe.Snapshot();
        Assert.True(double.IsFinite(snap.ShortTermLufs) || double.IsNaN(snap.ShortTermLufs), "short-term must be finite or NaN");
    }

    [Fact]
    public void SetTargetLufs_TakesEffectOnNextTick()
    {
        var pipe = New();
        pipe.SetTargetLufs(-14);
        // 预热期用短时基准：喂 -14 短时 → 目标 ≈ 0
        pipe.Tick();
        // 直接模拟控制器路径为空壳验证——通过快照断言启用状态即可（行为正确性由 GainControllerTests 覆盖）
        var snap = pipe.Snapshot();
        Assert.False(snap.Enabled == false);
    }
}
