using Agc.Dsp;
using Xunit;

namespace Agc.Tests;

public class KWeightingTests
{
    private const int Fs = 48000;

    private static double Response(double freq)
    {
        var input = TestAudio.Sine(freq, Fs, 0.25, 2.0);
        var k = new KWeighting();
        return TestAudio.ResponseDb(input, Fs, buf =>
        {
            k.Process(new[] { buf, (float[])buf.Clone() }, buf.Length);
        });
    }

    [Fact]
    public void Dc_IsStronglyAttenuated()
    {
        var input = new float[Fs];   // 全 1 直流
        Array.Fill(input, 1f);
        var output = (float[])input.Clone();
        new KWeighting().Process(new[] { output, (float[])output.Clone() }, output.Length);
        // 稳态测量（后半窗）：RLB 双极点在 z=0.99502，启动瞬态贡献了首窗大部分能量
        Assert.True(TestAudio.RmsDb(output, Fs / 2) < -100,
            $"steady-state DC attenuation should exceed 100 dB, got {TestAudio.RmsDb(output, Fs / 2)}");
    }

    [Fact]
    public void OneKHz_Response_NearZeroDb()
    {
        // 系数集在 1kHz 的综合增益约为 +0.6 dB（设计远点）；宽容差捕捉符号/顺序类错误
        double db = Response(1000);
        Assert.InRange(db, -1.5, 2.0);
    }

    [Fact]
    public void HighFrequency_IsBoosted_RelativeToOneKHz()
    {
        double db8k = Response(8000);
        double db1k = Response(1000);
        Assert.True(db8k > db1k + 2.0, $"8k ({db8k:F2} dB) should exceed 1k ({db1k:F2} dB) by >2 dB");
    }

    [Fact]
    public void LowFrequency_IsReduced_RelativeToOneKHz()
    {
        // BS.1770-4 48kHz 系数集下 100Hz 响应为 -1.13 dB、1kHz 为 +0.70 dB（差 1.83 dB）
        // 真实曲线只压 1.8 dB（RLB 拐点约 38-55 Hz）；上界要求在 3 dB 以上物理上不可达
        double db100 = Response(100);
        double db1k = Response(1000);
        Assert.True(db100 < db1k - 1.0, $"100Hz ({db100:F2} dB) should be below 1k ({db1k:F2} dB) by >1 dB");
    }
}
