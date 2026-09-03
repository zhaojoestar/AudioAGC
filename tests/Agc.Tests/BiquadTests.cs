using Agc.Dsp;
using Xunit;

namespace Agc.Tests;

public class BiquadTests
{
    private const int Fs = 48000;

    [Fact]
    public void LongWhiteNoise_ProducesFiniteOutput()
    {
        var rng = new Random(42);
        var filter = new Biquad(DspConstants.ShelfB0, DspConstants.ShelfB1,
            DspConstants.ShelfB2, DspConstants.ShelfA1, DspConstants.ShelfA2);
        for (int i = 0; i < Fs * 5; i++)
        {
            float y = filter.Process((float)rng.NextDouble() * 2 - 1);
            Assert.True(float.IsFinite(y));
        }
    }

    [Fact]
    public void Reset_RestoresCleanState()
    {
        var filter = new Biquad(DspConstants.ShelfB0, DspConstants.ShelfB1,
            DspConstants.ShelfB2, DspConstants.ShelfA1, DspConstants.ShelfA2);
        float firstPass = filter.Process(1f);   // 注入状态
        filter.Reset();
        float afterReset = filter.Process(1f);
        Assert.Equal(firstPass, afterReset, 6);
    }
}
