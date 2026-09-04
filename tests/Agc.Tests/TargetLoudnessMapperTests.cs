using Agc.Dsp;
using Xunit;

namespace Agc.Tests;

public class TargetLoudnessMapperTests
{
    [Fact]
    public void FiftyPercent_IsDefaultMinusSixteen()
    {
        Assert.Equal(-16.0, TargetLoudnessMapper.ToLufs(50), 6);
    }

    [Fact]
    public void ToLufs_UpperHalf_PiecewiseLinear()
    {
        Assert.Equal(-12.0, TargetLoudnessMapper.ToLufs(75), 6);
        Assert.Equal(-8.0, TargetLoudnessMapper.ToLufs(100), 6);
    }

    [Fact]
    public void ToLufs_LowerHalf_PiecewiseLinear()
    {
        Assert.Equal(-23.0, TargetLoudnessMapper.ToLufs(25), 6);
        Assert.Equal(-29.72, TargetLoudnessMapper.ToLufs(1), 1);
    }

    [Fact]
    public void ToLufs_ClampsOutOfRange()
    {
        Assert.Equal(-30.0, TargetLoudnessMapper.ToLufs(-5), 6);
        Assert.Equal(-8.0, TargetLoudnessMapper.ToLufs(150), 6);
    }

    [Fact]
    public void ToPercent_KnownAnchors()
    {
        Assert.Equal(0, TargetLoudnessMapper.ToPercent(-30));
        Assert.Equal(25, TargetLoudnessMapper.ToPercent(-23));
        Assert.Equal(50, TargetLoudnessMapper.ToPercent(-16));
        Assert.Equal(75, TargetLoudnessMapper.ToPercent(-12));
        Assert.Equal(100, TargetLoudnessMapper.ToPercent(-8));
    }

    [Fact]
    public void ToPercent_ClampsOutOfRange()
    {
        Assert.Equal(0, TargetLoudnessMapper.ToPercent(-40));
        Assert.Equal(100, TargetLoudnessMapper.ToPercent(-5));
    }

    [Fact]
    public void PercentRoundTrip_StaysWithinOnePercent()
    {
        foreach (int p in new[] { 1, 10, 33, 49, 50, 51, 66, 90, 99 })
            Assert.InRange(TargetLoudnessMapper.ToPercent(TargetLoudnessMapper.ToLufs(p)), p - 1, p + 1);
    }

    [Fact]
    public void ZeroPercent_IsMute_ButStillMapsToMinLufs()
    {
        Assert.True(TargetLoudnessMapper.IsMute(0));
        Assert.Equal(-30.0, TargetLoudnessMapper.ToLufs(0), 6);
        Assert.False(TargetLoudnessMapper.IsMute(1));
    }
}
