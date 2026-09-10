using Agc.Audio;
using Agc.Dsp;
using Xunit;

namespace Agc.Tests;

public class SystemVolumeBindingTests
{
    [Fact]
    public void NaNPercent_FallsBackToConfig()
    {
        var (lufs, mute) = SystemVolumeBinding.MapState(double.NaN, muted: false, fallbackLufs: -14);
        Assert.Equal(-14, lufs, 6);
        Assert.False(mute);
    }

    [Fact]
    public void FiftyPercent_MapsToDefaultMinusSixteen()
    {
        var (lufs, mute) = SystemVolumeBinding.MapState(50, muted: false, fallbackLufs: -16);
        Assert.Equal(-16, lufs, 6);
        Assert.False(mute);
    }

    [Fact]
    public void HundredPercent_MapsToLoudest()
    {
        var (lufs, mute) = SystemVolumeBinding.MapState(100, muted: false, fallbackLufs: -16);
        Assert.Equal(-8, lufs, 6);
        Assert.False(mute);
    }

    [Fact]
    public void ZeroPercent_MapsToMute()
    {
        var (lufs, mute) = SystemVolumeBinding.MapState(0, muted: false, fallbackLufs: -16);
        Assert.True(mute);
        Assert.Equal(-30, lufs, 6);
    }

    [Fact]
    public void FractionZeroishPercent_StillMutes()
    {
        var (_, mute) = SystemVolumeBinding.MapState(0.4, muted: false, fallbackLufs: -16);
        Assert.True(mute);
    }

    [Fact]
    public void SystemMute_ForcesMuteEvenAtFullVolume()
    {
        var (_, mute) = SystemVolumeBinding.MapState(100, muted: true, fallbackLufs: -16);
        Assert.True(mute);
    }

    [Fact]
    public void OnePercent_MapsToQuietLoudness()
    {
        var (lufs, mute) = SystemVolumeBinding.MapState(1, muted: false, fallbackLufs: -16);
        Assert.False(mute);
        Assert.Equal(-29.72, lufs, 1);
    }
}
