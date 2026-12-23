using Agc.Audio;
using Xunit;

namespace Agc.Tests;

public class SystemVolumeBindingTests
{
    [Fact]
    public void NaNPercent_FallsBackToUnityGain()
    {
        var (gainDb, mute) = SystemVolumeBinding.MapState(double.NaN, muted: false);
        Assert.Equal(0.0, gainDb, 6);
        Assert.False(mute);
    }

    [Fact]
    public void FiftyPercent_IsUnityGain()
    {
        var (gainDb, mute) = SystemVolumeBinding.MapState(50, muted: false);
        Assert.Equal(0.0, gainDb, 6);
        Assert.False(mute);
    }

    [Fact]
    public void HundredPercent_IsPlusEightDb()
    {
        var (gainDb, mute) = SystemVolumeBinding.MapState(100, muted: false);
        Assert.Equal(8.0, gainDb, 6);
        Assert.False(mute);
    }

    [Fact]
    public void ZeroPercent_MapsToMute()
    {
        var (gainDb, mute) = SystemVolumeBinding.MapState(0, muted: false);
        Assert.True(mute);
        Assert.Equal(-14.0, gainDb, 6);
    }

    [Fact]
    public void FractionZeroishPercent_StillMutes()
    {
        var (_, mute) = SystemVolumeBinding.MapState(0.4, muted: false);
        Assert.True(mute);
    }

    [Fact]
    public void SystemMute_ForcesMuteEvenAtFullVolume()
    {
        var (gainDb, mute) = SystemVolumeBinding.MapState(100, muted: true);
        Assert.True(mute);
        Assert.Equal(8.0, gainDb, 6);
    }

    [Fact]
    public void OnePercent_MapsToMinus13Point72Db()
    {
        var (gainDb, mute) = SystemVolumeBinding.MapState(1, muted: false);
        Assert.False(mute);
        Assert.Equal(-13.72, gainDb, 6);
    }
}
