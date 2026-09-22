namespace Agc.Audio;

/// 触发合并：Trigger() 重置窗口；窗口内无新触发才真正发出一次回调。
/// SMTC 换项常伴随多个元数据事件（标题/时间轴/播放状态），合并为一次段边界。
/// 线程契约：Trigger() 任意线程可调（SMTC 事件线程），回调跑在线程池上，两者天然并发。
/// 满窗判定用 TickCount64 时间戳余量法（尾沿防抖）：回调醒来距最近一次触发未满窗口就按
/// 剩余时间重排、不发出，满窗才 _fire()——「吞触发」（取消并发 Trigger 刚重排的窗口）与
/// 「多发」两个竞态方向都关闭；残余的「触发恰落在发出时刻」顶多多发一次，代价有界
///（设计 §6：SMTC 误报 = 一次多余活跃期归位，无持续副作用）。
/// Dispose 契约：Dispose 后不得再调用 Trigger()（Timer.Change 会抛回给调用方）；
/// 在途回调可能晚于 Dispose 执行（Timer.Dispose 不排干已排队回调），重排路径有 ODE 兜底。
public sealed class BoundaryDebouncer : IDisposable
{
    private readonly TimeSpan _window;
    private readonly Action _fire;
    private readonly System.Threading.Timer _timer;
    private long _lastTriggerMs;    // 最近一次 Trigger 的 Environment.TickCount64（满窗判定基准）

    public BoundaryDebouncer(TimeSpan window, Action fire)
    {
        // 构造即校验负窗口：否则错误推迟到首次 Trigger 的 Timer.Change 才抛，现场远离原因
        //（-1ms 更是被当作 Infinite 静默永不触发）——含 Timeout.InfiniteTimeSpan 一律拒绝
        ArgumentOutOfRangeException.ThrowIfNegative(window.Ticks, nameof(window));
        _window = window;
        _fire = fire;
        _timer = new System.Threading.Timer(_ => OnWindowElapsed(), null,
            Timeout.Infinite, Timeout.Infinite);
    }

    public void Trigger()
    {
        Interlocked.Exchange(ref _lastTriggerMs, Environment.TickCount64);
        _timer.Change(_window, Timeout.InfiniteTimeSpan);
    }

    private void OnWindowElapsed()
    {
        // 距最近一次触发未满窗口 = 回调排队期间又有新触发（窗口已被重置）：按剩余时间重排、
        // 本次不发出。此处绝不允许 Change(Infinite) 取消定时器——旧实现会把并发 Trigger 刚
        // 重排的窗口一并取消，孤立触发被整体吞掉（池线程排队延迟即拉宽竞态窗口，SMTC 元数据
        // 恰在系统忙碌时成簇到达）；任何 Trigger 都必须留下一次满窗评估。
        long remainMs = (long)_window.TotalMilliseconds
            - (Environment.TickCount64 - Interlocked.Read(ref _lastTriggerMs));
        if (remainMs > 0)
        {
            try { _timer.Change(TimeSpan.FromMilliseconds(remainMs), Timeout.InfiniteTimeSpan); }
            catch (ObjectDisposedException)
            {
                // Dispose 与在途回调并发：丢弃重排无语义损失（丢的只是关停期的尾沿）；
                // 异常绝不能逃出线程池回调——未处理异常会直接终止进程
            }
            return;
        }
        // _fire() 是订阅者回调，异常同样不得逃出线程池回调（未处理异常会直接终止进程）：
        // 吞掉保进程存活，边界信号本就尽力而为（丢一次代价有界，见类注）
        try { _fire(); }
        catch { /* 订阅者异常吞掉：宁丢一次边界，不把全进程陪葬 */ }
    }

    public void Dispose() => _timer.Dispose();
}

/// SMTC 媒体项变更的启发式判据（纯函数，可单测）：
/// a) 标题变化 = 换了视频/曲目；b) 时间轴大幅回跳 = 换项/跳转。
public static class SmtcHeuristics
{
    /// 时间轴 5s 门槛（基线/回跳两处共用此常量，勿再内联魔法值）：
    /// 基线口径「≥ 门槛」、回跳口径「> 门槛」（恰好 5s 不算），口径固定于此，
    /// 边界由 BoundaryDebouncerTests 的边界/反例行钉死。
    private static readonly TimeSpan JumpThreshold = TimeSpan.FromSeconds(5);

    public static bool IsTitleChange(string lastTitle, string newTitle)
        => lastTitle.Length > 0 && lastTitle != newTitle;

    /// 需已有 ≥5s 的时间轴位置，且回跳 >5s 才算（避免起播/首帧的 0 值抖动误报）
    public static bool IsPositionJumpBack(TimeSpan last, TimeSpan now)
        => last >= JumpThreshold && now + JumpThreshold < last;
}
