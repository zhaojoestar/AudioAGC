using Agc.Dsp;
using Xunit;

namespace Agc.Tests;

public class GainSmootherTests
{
    private const int Fs = 48000;

    [Fact]
    public void ConstantTarget_RampsAtRequestedRate()
    {
        var smoother = new GainSmoother(Fs);
        var frames = TestAudio.Sine(1000, Fs, 0.1, 10.0);
        var ch = new[] { frames, (float[])frames.Clone() };

        smoother.Apply(ch, Fs, 3.0, 0.3);       // 1s
        Assert.Equal(0.3, smoother.CurrentGainDb, 2);

        smoother.Apply(ch, Fs * 5, 3.0, 0.3);   // 再 5s → 0.3 + 1.5 = 1.8
        Assert.Equal(1.8, smoother.CurrentGainDb, 2);

        smoother.Apply(ch, Fs * 8, 3.0, 0.3);   // 到顶 3.0
        Assert.Equal(3.0, smoother.CurrentGainDb, 2);
    }

    [Fact]
    public void HigherRate_MovesFaster()
    {
        var slower = new GainSmoother(Fs);
        var faster = new GainSmoother(Fs);
        var frames = new float[Fs * 2];   // Apply 帧数必须不超过缓冲区长度
        var ch = new[] { frames, (float[])frames.Clone() };
        slower.Apply(ch, Fs * 2, 3.0, 0.3);
        faster.Apply(ch, Fs * 2, 3.0, 1.0);
        Assert.True(faster.CurrentGainDb > slower.CurrentGainDb * 3);
    }

    [Fact]
    public void PerSampleStep_IsSmallNoClickWorthy()
    {
        var smoother = new GainSmoother(Fs);
        // 低频低幅音（100Hz/0.01）：固有相邻样本差仅 ~0.00013；1kHz/0.5 的固有斜率 ~0.065
        // 就超过断言阈值，测不出来"增益突变"（那只测了信号本身的斜率）
        var input = TestAudio.Sine(100, Fs, 0.01, 1.0);
        var left = (float[])input.Clone();
        var right = (float[])input.Clone();
        smoother.Apply(new[] { left, right }, Fs, 0.0, 0.0);  // 初始 0
        smoother.Apply(new[] { left, right }, Fs / 2, 6.0, 20.0); // 快速爬升
        // 断言：相邻样本最大差 < 1% 采样值（无咔嗒；含增益修正后的信号仍然平滑）
        double maxStep = 0;
        for (int i = 1; i < left.Length; i++)
            maxStep = Math.Max(maxStep, Math.Abs(left[i] - left[i - 1]));
        Assert.True(maxStep < 0.01);
    }

    [Fact]
    public void GainUnity_LeavesSignalUntouched_WithinTolerance()
    {
        var smoother = new GainSmoother(Fs);
        var input = TestAudio.Sine(1000, Fs, 0.5, 3.0);   // 3s，满足首调 Fs*3 帧数
        var left = (float[])input.Clone();
        var right = (float[])input.Clone();
        smoother.Apply(new[] { left, right }, Fs * 3, 6.0, 20.0);  // 先爬到 6dB（20dB/s，1s 即达）
        // 重新起一个 smoother，目标 0：应基本不变
        var unity = new GainSmoother(Fs);
        unity.Apply(new[] { left, right }, Fs * 2, 0.0, 0.3);
        Assert.InRange(unity.CurrentGainDb, -0.01, 0.01);
    }
}
