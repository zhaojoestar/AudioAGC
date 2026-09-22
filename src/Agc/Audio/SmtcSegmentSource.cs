using Windows.Media.Control;
using Agc.Infrastructure;

namespace Agc.Audio;

/// ② SMTC 媒体项变更 → “新音频开始” 边界信号（覆盖无缝连播、多窗口起播）。
/// 判据（SmtcHeuristics，1s 防抖合并）：新会话出现 / 标题变化 / 时间轴大幅回跳。
/// WinRT 不可用时 Available=false：设置窗置灰开关，其余信号源照常（降级不报错）。
/// 已知误报代价：一次多余活跃期归位（~5s 后冻结），无持续副作用。
public sealed class SmtcSegmentSource : IDisposable
{
    private readonly IAgcLogger _log;
    private readonly BoundaryDebouncer _debouncer;
    // 两字典被三条并发事件路径（会话变更/元数据/时间轴）读写，成对共 _sync 一锁整体互斥：
    // Dictionary 并发写是结构性损坏（撕裂桶位、桶链成环挂死），不是丢更新类良性竞态——
    // 「媒体 App 边播边关」时 Remove 与迟到事件的再插入正好交错，catch 只吞异常修不了集合状态
    private readonly object _sync = new();
    private readonly Dictionary<GlobalSystemMediaTransportControlsSession, string> _titles = new();
    private readonly Dictionary<GlobalSystemMediaTransportControlsSession, TimeSpan> _positions = new();
    // Attach 过的会话留档：Dispose 时逐一退订（只清字典覆盖不到 Dispose 时仍存活的会话）
    private readonly List<GlobalSystemMediaTransportControlsSession> _attached = new();
    private GlobalSystemMediaTransportControlsSessionManager? _mgr;

    public event Action? BoundaryDetected;

    public bool Available { get; private set; }

    // 须在消息循环启动前构造（接线于 Application.Run 之前），勿移入 UI 事件：下方
    // GetAwaiter().GetResult() 同步阻塞，消息循环运行中的 STA 线程上等 WinRT 异步有封锁死锁风险
    public SmtcSegmentSource(IAgcLogger log)
    {
        _log = log;
        _debouncer = new BoundaryDebouncer(TimeSpan.FromSeconds(1), () => BoundaryDetected?.Invoke());
        try
        {
            _mgr = GlobalSystemMediaTransportControlsSessionManager.RequestAsync()
                .GetAwaiter().GetResult();
            _mgr.SessionsChanged += OnSessionsChanged;
            foreach (var s in _mgr.GetSessions()) Attach(s);
            Available = true;
            _log.Info("smtc: media session source started");
        }
        catch (Exception ex)
        {
            Available = false;
            _log.Warning("smtc: unavailable (" + ex.Message + "); media-change detection disabled");
        }
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender,
        SessionsChangedEventArgs args)
    {
        try
        {
            var live = sender.GetSessions().ToList();
            var liveSet = live.ToHashSet();
            lock (_sync)
            {
                foreach (var stale in _titles.Keys.Where(k => !liveSet.Contains(k)).ToList())
                {
                    _titles.Remove(stale);
                    _positions.Remove(stale);
                }
                foreach (var s in live)
                    if (!_titles.ContainsKey(s)) { Attach(s); _debouncer.Trigger(); }   // 新会话出现 = 新媒体源
            }
        }
        catch { /* 会话枚举竞态可忽略（吞异常但不修复集合状态，故增删在 _sync 锁内） */ }
    }

    // 已消失会话不主动退订（自用工具，泄漏面可忽略）；但 Dispose 时逐一退订 Attach 过的会话，
    // 否则存活会话的事件订阅会反向续命本对象、Dispose 后事件流继续 Trigger() 违反
    // BoundaryDebouncer「Dispose 后不得再调用 Trigger()」契约
    private void Attach(GlobalSystemMediaTransportControlsSession s)
    {
        lock (_sync)
        {
            _titles[s] = "";
            _positions[s] = TimeSpan.Zero;
            _attached.Add(s);
            s.MediaPropertiesChanged += OnMediaPropertiesChanged;
            s.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
        }
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession s,
        MediaPropertiesChangedEventArgs e) => _ = UpdateTitleAsync(s);

    private async Task UpdateTitleAsync(GlobalSystemMediaTransportControlsSession s)
    {
        try
        {
            var props = await s.TryGetMediaPropertiesAsync();
            string title = props.Title ?? "";
            lock (_sync)
            {
                // 会话可能在 await 期间被清理（键已删）：仅键仍在（存活）才判读/回写，
                // 否则会复活陈旧键（陈旧基线 + 泄漏，直到下次 SessionsChanged 才被修剪）
                if (_titles.TryGetValue(s, out var last))
                {
                    if (SmtcHeuristics.IsTitleChange(last, title))
                        _debouncer.Trigger();
                    _titles[s] = title;
                }
            }
        }
        catch { /* 元数据竞态可忽略（吞异常但不修复集合状态，故读改写在 _sync 锁内）；已知残余：
                   两次请求完成序不保可能后写陈旧标题，1s 防抖 + 设计 §6 误报代价封顶，留待真机留意 */ }
    }

    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession s,
        TimelinePropertiesChangedEventArgs e)
    {
        try
        {
            var now = s.GetTimelineProperties().Position;
            lock (_sync)
            {
                // 迟到的事件回调可能落在会话清理之后：仅键仍在（存活）才判读/回写，勿复活陈旧键
                if (_positions.TryGetValue(s, out var last))
                {
                    if (SmtcHeuristics.IsPositionJumpBack(last, now))
                        _debouncer.Trigger();
                    _positions[s] = now;
                }
            }
        }
        catch { /* 时间轴竞态可忽略（吞异常但不修复集合状态，故读改写在 _sync 锁内） */ }
    }

    public void Dispose()
    {
        if (_mgr != null) _mgr.SessionsChanged -= OnSessionsChanged;
        lock (_sync)
        {
            foreach (var s in _attached)
            {
                s.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                s.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
            }
            _attached.Clear();
        }
        _debouncer.Dispose();
    }
}
