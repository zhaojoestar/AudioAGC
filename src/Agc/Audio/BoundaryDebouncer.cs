namespace Agc.Audio;

/// 触发合并：Trigger() 重置窗口；窗口内无新触发才真正发出一次回调。
/// SMTC 换项常伴随多个元数据事件（标题/时间轴/播放状态），合并为一次段边界。
public sealed class BoundaryDebouncer : IDisposable
{
    private readonly TimeSpan _window;
    private readonly Action _fire;
    private readonly System.Threading.Timer _timer;

    public BoundaryDebouncer(TimeSpan window, Action fire)
    {
        _window = window;
        _fire = fire;
        _timer = new System.Threading.Timer(_ => OnWindowElapsed(), null,
            Timeout.Infinite, Timeout.Infinite);
    }

    public void Trigger() => _timer.Change(_window, Timeout.InfiniteTimeSpan);

    private void OnWindowElapsed()
    {
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _fire();
    }

    public void Dispose() => _timer.Dispose();
}

/// SMTC 媒体项变更的启发式判据（纯函数，可单测）：
/// a) 标题变化 = 换了视频/曲目；b) 时间轴大幅回跳 = 换项/跳转。
public static class SmtcHeuristics
{
    public static bool IsTitleChange(string lastTitle, string newTitle)
        => lastTitle.Length > 0 && lastTitle != newTitle;

    /// 需已有 ≥5s 的时间轴位置，且回跳 >5s 才算（避免起播/首帧的 0 值抖动误报）
    public static bool IsPositionJumpBack(TimeSpan last, TimeSpan now)
        => last > TimeSpan.FromSeconds(5) && now + TimeSpan.FromSeconds(5) < last;
}
