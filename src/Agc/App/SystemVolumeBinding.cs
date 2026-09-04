using Agc.Dsp;
using NAudio.CoreAudioApi;

namespace Agc.App;

/// 监听系统默认播放设备（VB-Cable）端点音量 → 映射为 AGC 目标响度（0-100% 分段线性）与静音。
/// 以 500ms 轮询读取（VB-Cable 端点的音量变更通知不可靠；轮询同时覆盖任务栏滑块、键盘音量键、程序内调节），
/// 设备变更时自动重绑定。映射为纯函数（MapState），轮询/COM 接线由实机验证。
public sealed class SystemVolumeBinding : IDisposable
{
    private const int PollMs = 500;

    private readonly DeviceManager _devices;
    private readonly Pipeline _pipeline;
    private readonly IAgcLogger _log;
    private readonly double _fallbackLufs;
    private readonly object _lock = new();
    private AudioEndpointVolume? _endpoint;
    private bool _running;
    private System.Threading.Timer? _poll;
    private volatile int _currentPercent = -1;
    private volatile bool _currentMuted;
    private double _lastPushedLufs = double.NaN;
    private bool _lastPushedMute;
    private bool _hasGoodState;
    private long _lastWarnTicks;

    public SystemVolumeBinding(DeviceManager devices, Pipeline pipeline, IAgcLogger log, double fallbackLufs)
    {
        _devices = devices;
        _pipeline = pipeline;
        _log = log;
        _fallbackLufs = fallbackLufs;
        _devices.DevicesChanged += () => { if (_running) Reload(); };
    }

    /// 最近一次推送到 pipeline 的音量百分比；-1 表示端点无音量（NaN 回退）
    public int CurrentPercent => _currentPercent;
    public bool CurrentMuted => _currentMuted;

    /// 系统音量百分比 + 静音态 → (目标 LUFS, AGC 是否静音)。NaN → 回退配置值。
    public static (double Lufs, bool Mute) MapState(double percent, bool muted, double fallbackLufs)
    {
        if (double.IsNaN(percent)) return (fallbackLufs, false);
        int p = (int)Math.Round(Math.Clamp(percent, 0, 100));
        if (muted || p <= 0) return (TargetLoudnessMapper.ToLufs(0), true);
        return (TargetLoudnessMapper.ToLufs(p), false);
    }

    public void Start()
    {
        _running = true;
        Reload();
        _poll = new System.Threading.Timer(_ => Push(), null, PollMs, PollMs);
    }

    private void Reload()
    {
        AudioEndpointVolume? endpoint = null;
        string deviceName = "";
        lock (_lock)
        {
            try { _endpoint?.Dispose(); } catch { }
            try
            {
                var dev = _devices.GetDefaultRenderDevice();
                deviceName = dev?.FriendlyName ?? "<none>";
                endpoint = dev?.AudioEndpointVolume;
                _endpoint = endpoint;
            }
            catch
            {
                _endpoint = null;
                endpoint = null;   // COM 在无音量端点/设备消失时会抛异常：回退配置值
            }
        }
        _log.Info($"volume binding: listening on '{deviceName}', hasEndpoint={endpoint != null}");
        Push();
    }

    private void Push()
    {
        double percent;
        bool systemMuted;
        bool failed = false;
        lock (_lock)
        {
            if (_endpoint == null) { percent = double.NaN; systemMuted = false; failed = true; }
            else
            {
                try
                {
                    float scalar = _endpoint.MasterVolumeLevelScalar;
                    if (!float.IsFinite(scalar)) throw new InvalidOperationException("scalar not finite");
                    percent = scalar * 100.0;
                    systemMuted = _endpoint.Mute;
                }
                catch (Exception ex)
                {
                    failed = true;
                    if (_endpoint != null) LogFailure(ex);
                    Reacquire();
                    percent = double.NaN;
                    systemMuted = false;
                }
            }
        }

        if (failed)
        {
            // VB-Cable 端点会周期性短暂失效（~0.5s）。失败时保持上次目标不动，
            // 避免目标在回退值间来回跳（响度抽 Pump）；从未获得过好值时才用配置兜底。
            if (!_hasGoodState)
            {
                var fb = MapState(double.NaN, false, _fallbackLufs);
                _lastPushedLufs = fb.Lufs;
                _lastPushedMute = fb.Mute;
                _log.Info($"volume binding: no endpoint read yet → target {fb.Lufs:F1} LUFS (config fallback)");
                _pipeline.SetTargetLufs(fb.Lufs);
                _pipeline.SetMute(fb.Mute);
            }
            return;
        }

        _hasGoodState = true;
        var (lufs, mute) = MapState(percent, systemMuted, _fallbackLufs);
        if (lufs != _lastPushedLufs || mute != _lastPushedMute)
        {
            _lastPushedLufs = lufs;
            _lastPushedMute = mute;
            _log.Info($"volume binding: {percent:F0}% (mute={systemMuted}) → target {lufs:F1} LUFS, mute={mute}");
        }
        _pipeline.SetTargetLufs(lufs);
        _pipeline.SetMute(mute);
        _currentPercent = double.IsNaN(percent) ? -1 : (int)Math.Round(Math.Clamp(percent, 0, 100));
        _currentMuted = mute;
    }

    /// 失败日志节流（VB-Cable 每 ~5s 失效一次，不刷屏；只记第一声与恢复）
    private void LogFailure(Exception ex)
    {
        long now = Environment.TickCount64;
        if (now - _lastWarnTicks > 30_000)
        {
            _lastWarnTicks = now;
            _log.Warning($"volume binding: read failed ({ex.GetType().Name}); keeping last target, re-acquiring endpoint");
        }
    }

    /// 丢弃当前端点对象并从默认设备重新获取（Push 已在 _lock 内调用，Monitor 可重入）
    private void Reacquire()
    {
        try { _endpoint?.Dispose(); } catch { }
        _endpoint = null;
        try
        {
            var dev = _devices.GetDefaultRenderDevice();
            _endpoint = dev?.AudioEndpointVolume;
        }
        catch { _endpoint = null; }
    }

    public void Dispose()
    {
        _running = false;
        _poll?.Dispose();
        lock (_lock)
        {
            try { _endpoint?.Dispose(); } catch { }
            _endpoint = null;
        }
    }
}
