namespace Agc.Config;

public sealed class AgcConfig
{
    public double TargetLufs { get; set; } = -16;
    public bool Muted { get; set; } = false;
    public string OutputDeviceId { get; set; } = "";
    public bool Autostart { get; set; } = false;
    public bool LowVolumeNotify { get; set; } = true;
    public bool LoggingEnabled { get; set; } = true;
    public bool FirstRunCompleted { get; set; } = false;

    // —— 分段调音（Segment Mode）：每段音频开始时调一次，之后增益冻结 ——
    public bool SegmentModeEnabled { get; set; } = true;
    public double SegmentSilenceGapSec { get; set; } = 10;
    public double SegmentSilenceGateLufs { get; set; } = -60;
    public bool SegmentUseSmtc { get; set; } = true;
    public bool SegmentUseSessionEvents { get; set; } = true;
}
