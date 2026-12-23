using Agc.Dsp;
using Agc.Infrastructure;
using NAudio.CoreAudioApi;

namespace Agc.Audio;

/// 监听系统默认播放设备（VB-Cable）端点音量 → 独立输出增益（0-100% 分段线性）与静音。
/// 端点音量不衰减 AGC 的采集输入（实机探针 0.0 dB），因此把它反馈为 Pipeline 的输出增益
/// （AGC 归一之后、限幅之前），不参与 AGC 目标与内容归一（当前仅保留 -15 dB 压制上限）。
/// 以 500ms 轮询读取（VB-Cable 端点的音量变更通知不可靠；轮询同时覆盖任务栏滑块、键盘音量键、程序内调节），
/// 设备变更时自动重绑定。映射为纯函数（MapState），轮询/COM 接线由实机验证。
///
/// COM 生命周期注意（实机根因，2026-09-04）：NAudio 的 MMDevice 缓存其构造的 AudioEndpointVolume，
/// 而 MMDevice 终结器（~MMDevice → Dispose → Marshal.ReleaseComObject）会在 GC 时释放仍被读取的接口引用；
/// 该 COM 对象身份的 RCW 随之被"分离"，此后所有读取（包括重新 Activate 出的"新"端点，因为 CLR 按对象身份
/// 复用了已分离的 RCW）都抛 InvalidComObjectException——旧代码 Reload/Reacquire 里 "Dispose 旧端点再重取"
/// 正是手动触发这一毒化。因此本类：① _device 与 _endpoint 同存活（保留创建端点的 MMDevice，防止其终结器在
/// 运行期释放共享接口）；② 重绑时旧对进 _retired 保活，运行期绝不 Dispose，进程退出统一清理；
/// ③ 每次重绑定使用全新 MMDeviceEnumerator，避开共享枚举器上可能陈旧的对象。
public sealed class SystemVolumeBinding : IDisposable
{
    private const int PollMs = 500;
    private const int RebindMs = 2000;    // 重绑节流：失败时最多每 2s 重试一次
    private const int RetiredCap = 16;    // 旧对保活上限（设备变更极少发生，仅防御极端循环）

    private readonly DeviceManager _devices;
    private readonly Pipeline _pipeline;
    private readonly IAgcLogger _log;
    private readonly object _lock = new();
    private MMDevice? _device;            // 创建 _endpoint 的源对象，必须同存活（见类注释 ①）
    private AudioEndpointVolume? _endpoint;
    private readonly List<MMDevice> _retired = new();
    private bool _running;
    private System.Threading.Timer? _poll;
    private volatile int _currentPercent = -1;
    private volatile bool _currentMuted;
    private double _currentGainDb;
    private double _lastPushedGainDb = double.NaN;
    private bool _lastPushedMute;
    private bool _hasGoodState;
    private long _lastWarnTicks;
    private long _lastRebindTicks;

    public SystemVolumeBinding(DeviceManager devices, Pipeline pipeline, IAgcLogger log)
    {
        _devices = devices;
        _pipeline = pipeline;
        _log = log;
        _devices.DevicesChanged += () => { if (_running) Reload(); };
    }

    /// 最近一次推送到 pipeline 的音量百分比；-1 表示端点无音量（NaN 回退）
    public int CurrentPercent => _currentPercent;
    public bool CurrentMuted => _currentMuted;
    /// 最近一次推送到 pipeline 的输出增益（dB）；从未读到端点时为 0 dB
    public double CurrentGainDb => Volatile.Read(ref _currentGainDb);

    /// 系统音量百分比 + 静音态 → (输出增益 dB, 是否静音)。NaN → 0 dB 回退。
    public static (double GainDb, bool Mute) MapState(double percent, bool muted)
    {
        if (double.IsNaN(percent)) return (0.0, false);
        int p = (int)Math.Round(Math.Clamp(percent, 0, 100));
        if (muted || UserVolumeCurve.IsMute(p)) return (UserVolumeCurve.ToGainDb(p), true);
        return (UserVolumeCurve.ToGainDb(p), false);
    }

    public void Start()
    {
        _running = true;
        TryRebind(force: true);
        _poll = new System.Threading.Timer(_ => Push(), null, PollMs, PollMs);
    }

    /// 重绑：全新枚举器取默认设备 → 保活旧对、换新对。绝不在运行期 Dispose 旧端点（见类注释）。
    private void Reload()
    {
        string deviceName = "";
        MMDevice? nextDevice = null;
        AudioEndpointVolume? nextEndpoint = null;
        var enumerator = new MMDeviceEnumerator();
        try
        {
            var dev = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            deviceName = dev?.FriendlyName ?? "<none>";
            if (dev != null)
            {
                nextDevice = dev;
                nextEndpoint = dev.AudioEndpointVolume;   // COM 在无音量端点/设备消失时抛异常
            }
        }
        catch
        {
            // 保留当前状态，下个节流窗口再试
        }
        finally
        {
            enumerator.Dispose();   // 设备对象为独立引用，释放枚举器不影响其有效性
        }

        lock (_lock)
        {
            if (nextEndpoint != null && nextDevice != null)
            {
                if (_endpoint != null) Retire(_device!);
                _device = nextDevice;
                _endpoint = nextEndpoint;
            }
        }
        _log.Info($"volume binding: listening on '{deviceName}', hasEndpoint={nextEndpoint != null}");
        Push();
    }

    private void Push()
    {
        double percent;
        bool systemMuted;
        bool failed = false;
        lock (_lock)
        {
            if (_endpoint == null)
            {
                // 尚无可用端点（启动即无设备/从未重绑成功）：节流重试
                TryRebind();
                percent = double.NaN;
                systemMuted = false;
                failed = true;
            }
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
                    TryRebind();
                    percent = double.NaN;
                    systemMuted = false;
                }
            }
        }

        if (failed)
        {
            // 读取瞬时失败/无端点：保持上次输出增益不动，避免输出在回退值间来回跳；
            // 从未获得过好值时才用 0 dB 兜底（即 AGC 目标响度）。
            if (!_hasGoodState)
            {
                var fb = MapState(double.NaN, false);
                _lastPushedGainDb = fb.GainDb;
                _lastPushedMute = fb.Mute;
                _log.Info($"volume binding: no endpoint read yet → output {fb.GainDb:F1} dB (fallback)");
                _pipeline.SetOutputGainDb(fb.GainDb);
                _pipeline.SetMute(fb.Mute);
                Volatile.Write(ref _currentGainDb, fb.GainDb);
            }
            return;
        }

        _hasGoodState = true;
        var (gainDb, mute) = MapState(percent, systemMuted);
        if (gainDb != _lastPushedGainDb || mute != _lastPushedMute)
        {
            _lastPushedGainDb = gainDb;
            _lastPushedMute = mute;
            _log.Info($"volume binding: {percent:F0}% (mute={systemMuted}) → output {gainDb:F1} dB, mute={mute}");
        }
        _pipeline.SetOutputGainDb(gainDb);
        _pipeline.SetMute(mute);
        _currentPercent = double.IsNaN(percent) ? -1 : (int)Math.Round(Math.Clamp(percent, 0, 100));
        _currentMuted = mute;
        Volatile.Write(ref _currentGainDb, gainDb);
    }

    /// 节流重绑；force 用于启动即拉取。
    private void TryRebind(bool force = false)
    {
        long now = Environment.TickCount64;
        if (!force && now - _lastRebindTicks < RebindMs) return;
        _lastRebindTicks = now;
        Reload();
    }

    /// 失败日志节流（避免频繁重绑失败时刷屏；只记第一声）
    private void LogFailure(Exception ex)
    {
        long now = Environment.TickCount64;
        if (now - _lastWarnTicks > 30_000)
        {
            _lastWarnTicks = now;
            _log.Warning($"volume binding: read failed ({ex.GetType().Name}); keeping last output gain, re-acquiring endpoint");
        }
    }

    /// 旧绑定对保活：运行期绝不 Release（其销毁会经 MMDevice 终结器释放共享接口，毒化后续读取）。
    /// 超出上限（极端循环）才放行最旧一对——当前端点仍引用同一 COM 对象，计数不会走空。
    private void Retire(MMDevice old)
    {
        _retired.Add(old);
        if (_retired.Count > RetiredCap) _retired.RemoveAt(0);
    }

    public void Dispose()
    {
        _running = false;
        _poll?.Dispose();
        lock (_lock)
        {
            // 进程退出统一清理。MMDevice.Dispose 会释放其缓存的 AudioEndpointVolume（即 _endpoint），
            // 因此只需释放 _device，避免对同一接口重复 Release。
            try { _device?.Dispose(); } catch { }
            foreach (var d in _retired) { try { d.Dispose(); } catch { } }
            _retired.Clear();
            _device = null;
            _endpoint = null;
        }
    }
}
