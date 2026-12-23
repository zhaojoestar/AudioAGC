using Agc.Dsp;
using Xunit;

namespace Agc.Tests;

public class UserVolumeCurveTests
{
    [Theory]
    [InlineData(0, -14.0)]
    [InlineData(1, -13.72)]
    [InlineData(10, -11.2)]
    [InlineData(25, -7.0)]
    [InlineData(50, 0.0)]
    [InlineData(75, 4.0)]
    [InlineData(100, 8.0)]
    public void ToGainDb_Anchors(int percent, double expected)
    {
        Assert.Equal(expected, UserVolumeCurve.ToGainDb(percent), 6);
    }

    [Fact]
    public void ToGainDb_ClampsOutOfRange()
    {
        Assert.Equal(-14.0, UserVolumeCurve.ToGainDb(-5), 6);
        Assert.Equal(8.0, UserVolumeCurve.ToGainDb(150), 6);
    }

    [Fact]
    public void ToGainDb_IsMonotonic()
    {
        double prev = double.NegativeInfinity;
        for (int p = 0; p <= 100; p++)
        {
            double g = UserVolumeCurve.ToGainDb(p);
            Assert.True(g >= prev);
            prev = g;
        }
    }

    [Theory]
    [InlineData(-16, 50, -16)]
    [InlineData(-16, 100, -8)]
    [InlineData(-16, 10, -27.2)]
    [InlineData(-20, 50, -20)]
    public void ToNominalLufs_AddsBaseTarget(double baseLufs, int percent, double expected)
    {
        Assert.Equal(expected, UserVolumeCurve.ToNominalLufs(percent, baseLufs), 6);
    }

    [Fact]
    public void ZeroPercent_IsMute()
    {
        Assert.True(UserVolumeCurve.IsMute(0));
        Assert.False(UserVolumeCurve.IsMute(1));
    }
}
