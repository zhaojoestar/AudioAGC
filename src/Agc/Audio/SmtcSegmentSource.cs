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
    private readonly Dictionary<GlobalSystemMediaTransportControlsSession, string> _titles = new();
    private readonly Dictionary<GlobalSystemMediaTransportControlsSession, TimeSpan> _positions = new();
    private GlobalSystemMediaTransportControlsSessionManager? _mgr;

    public event Action? BoundaryDetected;

    public bool Available { get; private set; }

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
            foreach (var stale in _titles.Keys.Where(k => !liveSet.Contains(k)).ToList())
            {
                _titles.Remove(stale);
                _positions.Remove(stale);
            }
            foreach (var s in live)
                if (!_titles.ContainsKey(s)) { Attach(s); _debouncer.Trigger(); }   // 新会话出现 = 新媒体源
        }
        catch { /* 会话枚举竞态可忽略 */ }
    }

    // 消失的会话其事件订阅随对象生命周期自然失效，不显式退订（自用工具，泄漏面可忽略）
    private void Attach(GlobalSystemMediaTransportControlsSession s)
    {
        _titles[s] = "";
        _positions[s] = TimeSpan.Zero;
        s.MediaPropertiesChanged += OnMediaPropertiesChanged;
        s.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession s,
        MediaPropertiesChangedEventArgs e) => _ = UpdateTitleAsync(s);

    private async Task UpdateTitleAsync(GlobalSystemMediaTransportControlsSession s)
    {
        try
        {
            var props = await s.TryGetMediaPropertiesAsync();
            string title = props.Title ?? "";
            if (_titles.TryGetValue(s, out var last) && SmtcHeuristics.IsTitleChange(last, title))
                _debouncer.Trigger();
            _titles[s] = title;
        }
        catch { /* 元数据竞态可忽略 */ }
    }

    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession s,
        TimelinePropertiesChangedEventArgs e)
    {
        try
        {
            var now = s.GetTimelineProperties().Position;
            if (_positions.TryGetValue(s, out var last) && SmtcHeuristics.IsPositionJumpBack(last, now))
                _debouncer.Trigger();
            _positions[s] = now;
        }
        catch { /* 时间轴竞态可忽略 */ }
    }

    public void Dispose()
    {
        if (_mgr != null) _mgr.SessionsChanged -= OnSessionsChanged;
        _debouncer.Dispose();
    }
}
