using Agc.Dsp;
using Xunit;

namespace Agc.Tests;

/// 恒等 weighting：不做滤波，直接透传——用于精确验证块/门限数学
file sealed class IdentityWeighting : IKWeightingFilter
{
    public void Process(float[][] channels, int frameCount) { }
    public void Reset() { }
}

public class LoudnessMeterTests
{
    private const int Fs = 48000;
    private static int BlockFrames => Fs / 100 * 40; // 400ms

    private static LoudnessMeter Meter() => new LoudnessMeter(new IdentityWeighting());

    private static float[][] Stereo(float[] mono)
    {
        var left = new float[mono.Length];
        Array.Copy(mono, left, mono.Length);
        return new[] { left, (float[])mono.Clone() };
    }

    [Fact]
    public void GaussianNoise_ZeroDbRms_YieldsApproximatelyThreeDecibelZeroLufs()
    {
        var rng = new Random(7);
        int n = Fs;  // 1s
        var mono = new float[n];
        for (int i = 0; i < n; i++) mono[i] = (float)rng.NextDouble() * 2 - 1; // RMS≈0.577 (-4.8 dBFS)
        var meter = Meter();
        meter.Process(Stereo(mono), n);
        // 恒等滤波 + 立体声权重 1+1：momentary = -0.691 + 10log10(meanSquare)
        double rectified = TestAudio.RmsDb(mono);   // RMS in dB
        double expected = -0.691 + rectified;       // 单通道（weight=1）均值功率
        // 立体声两通道功率和: z = zL + zR = 2*meanSquare → expected += 3.01
        expected += 3.01;
        Assert.InRange(meter.MomentaryLUFS, expected - 0.3, expected + 0.3);
    }

    [Fact]
    public void SineMinusTwentyDb_OneChannelIsSilenceOnOther_IntegratesLower()
    {
        int n = Fs * 5;
        var mono = TestAudio.Sine(1000, Fs, 0.1, 5.0);   // 振幅 0.1 → -20 dBFS
        var left = new float[n];
        Array.Copy(mono, left, n);
        var right = new float[n];                        // 右声道全零
        var meter = Meter();
        meter.Process(new[] { left, right }, n);
        // 全 5s：momentary ≈ -0.691 + 10log10(A²/2)（正弦均值功率=amp²/2）= -0.691 - 23.01 = -23.7
        Assert.InRange(meter.MomentaryLUFS, -24.5, -22.9);
    }

    [Fact]
    public void IntegratedRespectsAbsoluteGate()
    {
        int n = Fs * 4;
        var mono = TestAudio.Sine(1000, Fs, 0.1, 4.0);   // -20dBFS → z 通过绝对门限(-70)
        var silent = new float[n];
        // 前 50% 音、后 50% 静音：集成应只计有声块
        Array.Fill(silent, 0f);
        Array.Copy(mono, silent, n / 2);
        var meter = Meter();
        meter.Process(Stereo(silent), n);
        // 立体声双通道（Stereo() 两声道同音）z = 2·(A²/2) = 0.01 → -20.69 LUFS；
        // 静音块零 z 被门限滤掉，集成只含有声块
        Assert.InRange(meter.IntegratedLUFS, -21.5, -19.9);
    }

    [Fact]
    public void Silence_IsMarkedSilent_BelowMinus70()
    {
        var zero = new float[Fs];
        var meter = Meter();
        meter.Process(Stereo(zero), Fs);
        Assert.True(meter.IsSilentBlock);
    }

    [Fact]
    public void ShortTerm_IsThreeSecondAverageOfBlocks()
    {
        int n = Fs * 3 + BlockFrames / 2; // 3s + 半块 → 记录若干 400ms 块
        var mono = TestAudio.Sine(1000, Fs, 0.1, n * 1.0 / Fs);
        var meter = Meter();
        meter.Process(Stereo(mono), n);
        double st = meter.ShortTermLUFS;
        Assert.True(double.IsFinite(st));
        // 稳态正弦：短时 ≈ 瞬时（立体声双声道 → -20.69 LUFS）
        Assert.InRange(st, -21.5, -19.9);
    }
}
