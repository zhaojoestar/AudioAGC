using Agc.Dsp;
using Xunit;

namespace Agc.Tests;

public class PeakLimiterTests
{
    private const int Fs = 48000;

    private static float[][] Stereo(float[] mono) => new[] { (float[])mono.Clone(), (float[])mono.Clone() };

    [Fact]
    public void BelowThreshold_IsUntouched()
    {
        var limiter = new PeakLimiter(Fs, -1.0, 10, 50);
        var input = TestAudio.Sine(1000, Fs, 0.5, 1.0);  // -6 dBFS
        var outBuf = Stereo(input);
        limiter.Process(outBuf, input.Length);
        double db = TestAudio.RmsDb(outBuf[0]) - TestAudio.RmsDb(input);
        Assert.True(Math.Abs(db) < 0.3, $"unexpected change {db:F3} dB");
    }

    [Fact]
    public void HotSine_OutputNeverExceedsThreshold()
    {
        var limiter = new PeakLimiter(Fs, -1.0, 10, 50);
        var input = TestAudio.Sine(1000, Fs, 1.2, 1.0);   // +1.6 dBFS 削波源
        var outBuf = Stereo(input);
        limiter.Process(outBuf, input.Length);
        double peak = 0;
        for (int i = 0; i < outBuf[0].Length; i++)
            peak = Math.Max(peak, Math.Abs(outBuf[0][i]));
        double peakDb = 20 * Math.Log10(peak);
        Assert.True(peakDb <= -0.9, $"peak {peakDb:F3} dB exceeds -1 dBFS tolerance");
    }

    [Fact]
    public void Impulse_IsCaughtAfterLookahead()
    {
        var limiter = new PeakLimiter(Fs, -1.0, 10, 50);
        int n = Fs;
        var input = new float[n];
        input[n / 2] = 1.0f;          // 单样本峰值（延迟 10ms 后落在缓冲区内，应被捕捉）
        var outBuf = Stereo(input);
        limiter.Process(outBuf, n);
        double peak = 0;
        for (int i = 0; i < n; i++) peak = Math.Max(peak, Math.Abs(outBuf[0][i]));
        double peakDb = 20 * Math.Log10(peak);
        Assert.True(peakDb <= -0.9, $"impulse peak {peakDb:F3} dB not limited");
    }

    [Fact]
    public void Release_RecoversOver50ms()
    {
        var limiter = new PeakLimiter(Fs, -1.0, 10, 50);
        int n = Fs;
        var input = new float[n];
        for (int i = 0; i < n / 2; i++) input[i] = 1.2f;  // 前半段火热
        var outBuf = Stereo(input);
        limiter.Process(outBuf, n);
        // 后半段持续被压低为限幅值
        double tailRms = TestAudio.RmsDb(outBuf[0], n / 4);
        Assert.True(tailRms < TestAudio.RmsDb(input, n / 4), "tail should be attenuated");
        // 再给安静段 -> 增益应恢复（用瞬时压制量断言，而不是累计最大值）
        var calm = new float[n];
        for (int i = 0; i < n; i++) calm[i] = 0.1f;
        limiter.Process(Stereo(calm), n);
        Assert.True(limiter.CurrentReductionDb < 0.5, "should recover after release window");
    }
}
