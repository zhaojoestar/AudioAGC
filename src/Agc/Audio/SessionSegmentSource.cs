using NAudio.CoreAudioApi.Interfaces;
using Agc.Infrastructure;

namespace Agc.Audio;

/// 会话活性差异纯逻辑：新出现的 Active 会话、或 Inactive→Active = 应用起播边界。
/// 首轮快照只建基线（AGC 启动时已在播放的声音不触发边界，由 gate 的 Listening 规则接管）。
public sealed class SessionActivityTracker
{
    private readonly Dictionary<string, bool> _known = new();   // 会话实例 ID → 是否 Active
    private bool _baselined;

    /// 报告本轮会话快照（id, active）；返回是否应触发边界。
    public bool Observe(IEnumerable<KeyValuePair<string, bool>> snapshot)
    {
        bool boundary = false;
        var seen = new HashSet<string>();
        foreach (var kv in snapshot)
        {
            seen.Add(kv.Key);
            if (_known.TryGetValue(kv.Key, out bool was))
            {
                if (kv.Value && !was) boundary = true;          // Inactive → Active：应用起播
            }
            else if (_baselined && kv.Value)
            {
                boundary = true;                                // 新出现的 Active 会话
            }
            _known[kv.Key] = kv.Value;
        }
        foreach (var stale in _known.Keys.Where(k => !seen.Contains(k)).ToList())
            _known.Remove(stale);
        if (!_baselined) { _baselined = true; return false; }
        return boundary;
    }
}

/// ③ WASAPI 会话起播 → “新音频开始” 边界信号。
/// 200ms 轮询 CABLE Input 渲染端点上的会话表（轮询而非 COM 事件回调：规避本项目已知的
/// 共享枚举器陈旧 COM 状态问题，200ms 延迟对 5s 段头窗口无感）。
/// 已知噪声：微信/系统提示音的会话也会激活（会话级无法分辨内容），介意可在设置中关闭本信号源。
public sealed class SessionSegmentSource : IDisposable
{
    private readonly DeviceManager _devices;
    private readonly IAgcLogger _log;
    private readonly SessionActivityTracker _tracker = new();
    private readonly object _lock = new();
    private readonly System.Threading.Timer _timer;
    private NAudio.CoreAudioApi.AudioSessionManager? _mgr;
    private bool _faulted;                              // 故障记忆：只在「正常→故障」转换记一条日志
    private volatile bool _disposed;

    public event Action? BoundaryDetected;

    public SessionSegmentSource(DeviceManager devices, IAgcLogger log, int pollMs = 200)
    {
        _devices = devices;
        _log = log;
        _devices.DevicesChanged += OnDevicesChanged;
        _timer = new System.Threading.Timer(_ => Poll(), null, pollMs, pollMs);
        _log.Info("session-watcher: started (" + pollMs + "ms poll on CABLE Input)");
    }

    /// 设备变更后丢弃缓存的会话管理器（陈旧 COM 句柄），下轮重建
    private void OnDevicesChanged() { lock (_lock) _mgr = null; }

    private void Poll()
    {
        bool boundary;
        lock (_lock)
        {
            try
            {
                _mgr ??= _devices.GetVirtualCableRenderDevice()?.AudioSessionManager;
                if (_mgr == null) return;                       // 声卡不在：跳过，心跳恢复后继续
                _mgr.RefreshSessions();
                var snapshot = new List<KeyValuePair<string, bool>>();
                var sessions = _mgr.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    var s = sessions[i];
                    snapshot.Add(new KeyValuePair<string, bool>(
                        s.GetSessionInstanceIdentifier,
                        s.State == AudioSessionState.AudioSessionStateActive));
                }
                boundary = _tracker.Observe(snapshot);
                _faulted = false;                           // 恢复正常：允许下次故障再记一条
            }
            catch (Exception ex)
            {
                _mgr = null;                                    // 陈旧 COM 句柄：丢弃缓存，下轮重建
                // 故障可观测性只记「正常→故障」状态转换一条，不每次 catch 都记：
                // COM 持续坏时 200ms 一条会刷爆日志，一条异常细节足够定位
                if (!_faulted)
                {
                    _faulted = true;
                    _log.Warning("session-watcher: session enumeration failed (" + ex.Message
                        + "); cached session manager discarded, rebuilding next poll");
                }
                return;
            }
        }
        // 派发前检查 _disposed：Timer.Dispose 不排干在途回调，Dispose 后不得再驱动下游
        //（同 SmtcSegmentSource 的关停契约）。
        // 订阅者回调异常也不得逃出线程池 Timer 回调（未处理异常会直接终止进程）：
        // 吞掉保进程存活，边界信号尽力而为，宁丢一次边界（同 BoundaryDebouncer）
        if (boundary && !_disposed)
        {
            try { BoundaryDetected?.Invoke(); }
            catch { /* 订阅者异常吞掉：宁丢一次边界，不把全进程陪葬 */ }
        }
    }

    public void Dispose()
    {
        _disposed = true;                           // 先立标志再停 Timer：在途回调见标志即不再派发
        _timer.Dispose();
        _devices.DevicesChanged -= OnDevicesChanged;
    }
}
