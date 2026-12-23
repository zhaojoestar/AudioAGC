using Agc.Config;
using Xunit;

namespace Agc.Tests;

public class ConfigStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "agc-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string Path1 => Path.Combine(_dir, "config.json");

    [Fact]
    public void MissingFile_ReturnsDefaults()
    {
        var cfg = ConfigStore.Load(Path1);
        Assert.Equal(-16.0, cfg.TargetLufs);
        Assert.True(cfg.LoggingEnabled);
        Assert.False(cfg.FirstRunCompleted);
    }

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var cfg = new AgcConfig { TargetLufs = -14, OutputDeviceId = "foo", Autostart = true, Muted = true };
        ConfigStore.Save(Path1, cfg);
        var loaded = ConfigStore.Load(Path1);
        Assert.Equal(-14, loaded.TargetLufs);
        Assert.Equal("foo", loaded.OutputDeviceId);
        Assert.True(loaded.Autostart);
        Assert.True(loaded.Muted);
    }

    [Fact]
    public void OldConfig_WithoutMutedField_DefaultsFalse()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path1, "{\"TargetLufs\": -16, \"Autostart\": false }");
        var cfg = ConfigStore.Load(Path1);
        Assert.False(cfg.Muted);
    }

    [Fact]
    public void OldConfig_WithRemovedLowVolumeNotify_StillLoads()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path1, "{\"TargetLufs\": -14, \"LowVolumeNotify\": true }");
        var cfg = ConfigStore.Load(Path1);
        Assert.Equal(-14.0, cfg.TargetLufs);
    }

    [Fact]
    public void CorruptJson_BacksUpAndReturnsDefaults()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path1, "{ not json !!!");
        var cfg = ConfigStore.Load(Path1);
        Assert.Equal(-16.0, cfg.TargetLufs);              // 默认
        Assert.True(File.Exists(Path1 + ".bak"));          // 备份存在
        Assert.False(File.Exists(Path1 + ".bak.bak"));     // 不会重复备份
    }

    [Fact]
    public void Save_WritesAtomically()
    {
        var cfg = new AgcConfig();
        ConfigStore.Save(Path1, cfg);
        var text = File.ReadAllText(Path1);
        Assert.Contains("TargetLufs", text);
    }

    [Fact]
    public void SegmentFields_DefaultAndRoundTrip()
    {
        var cfg = new AgcConfig
        {
            SegmentModeEnabled = false,
            SegmentSilenceGapSec = 20,
            SegmentSilenceGateLufs = -50,
            SegmentUseSmtc = false,
            SegmentUseSessionEvents = false,
        };
        ConfigStore.Save(Path1, cfg);
        var loaded = ConfigStore.Load(Path1);
        Assert.False(loaded.SegmentModeEnabled);
        Assert.Equal(20.0, loaded.SegmentSilenceGapSec, 3);
        Assert.Equal(-50.0, loaded.SegmentSilenceGateLufs, 3);
        Assert.False(loaded.SegmentUseSmtc);
        Assert.False(loaded.SegmentUseSessionEvents);
    }

    [Fact]
    public void OldConfig_WithoutSegmentFields_Defaults()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path1, "{\"TargetLufs\": -16, \"Autostart\": false }");
        var cfg = ConfigStore.Load(Path1);
        Assert.True(cfg.SegmentModeEnabled);
        Assert.Equal(10.0, cfg.SegmentSilenceGapSec, 3);
        Assert.Equal(-60.0, cfg.SegmentSilenceGateLufs, 3);
        Assert.True(cfg.SegmentUseSmtc);
        Assert.True(cfg.SegmentUseSessionEvents);
    }

    [Fact]
    public void SegmentFields_ClampedOnLoad()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path1, "{\"SegmentSilenceGapSec\": 100, \"SegmentSilenceGateLufs\": -10 }");
        var cfg = ConfigStore.Load(Path1);
        Assert.Equal(60.0, cfg.SegmentSilenceGapSec, 3);
        Assert.Equal(-40.0, cfg.SegmentSilenceGateLufs, 3);
    }
}
