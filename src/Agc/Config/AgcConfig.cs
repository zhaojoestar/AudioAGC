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
}
