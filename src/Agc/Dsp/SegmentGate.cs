namespace Agc.Dsp;

public enum SegmentState { Listening, Armed, Active, Frozen }

public sealed class SegmentGateOptions
{
    public bool Enabled = true;
    /// 静音持续 ≥ N 秒视为段边界（设置范围 3–60s）
    public double SilenceGapSec = 10.0;
    /// 静音电平门限（LUFS，设置范围 -80–-40）
    public double SilenceGateLufs = -60.0;
    /// 起始确认回差：超过门限 +5 dB 才算“恢复有声”（防门限附近抖动）
    public double OnsetMarginDb = 5.0;
    /// 段头活跃期时长（s）：内允许实时归位，到点冻结
    public double HeadWindowSec = 5.0;
    /// ②SMTC 媒体切换信号开关
    public bool UseSmtc = true;
    /// ③会话起播信号开关
    public bool UseSessionEvents = true;
}

/// 分段状态机（①静音间隙内置；②③外部信号经 NotifyBoundary 汇入，见后续任务）。
/// 纯逻辑、无音频依赖：每 100ms 由 Pipeline.Tick 喂一次瞬时响度（NaN 视为无声）。
/// 状态语义：
///   Listening 起步（无段）→ 有声即首段 Active；
///   Armed 已确认 ≥N 秒静音、等待恢复（起始需越过门限+回差）；
///   Active 段头活跃期（只累计有声时间，起播缓冲静音不耗窗口）；
///   Frozen 增益冻结，直到静音 ≥N（→Armed）或外部边界事件。
public sealed class SegmentGate
{
    private readonly SegmentGateOptions _o;
    private readonly double _tickPeriod;
    private double _silenceSec;
    private double _headSec;
    private bool _startPending;

    public SegmentGate(SegmentGateOptions options, double tickPeriodSec = 0.1)
    {
        _o = options;
        _tickPeriod = tickPeriodSec;
    }

    /// 运行期热改参数（设置窗保存时直写），Tick 每次现读
    public SegmentGateOptions Options => _o;
    public bool Enabled => _o.Enabled;
    public SegmentState State { get; private set; } = SegmentState.Listening;

    /// 进入 Active 的一次性标记（供 Pipeline 重置集成窗）；消费即清，段头结束仍未消费则失效。
    public bool ConsumeSegmentStart()
    {
        bool v = _startPending;
        _startPending = false;
        return v;
    }

    public void Reset()
    {
        State = SegmentState.Listening;
        _silenceSec = 0;
        _headSec = 0;
        _startPending = false;
    }

    /// 控制线程每 100ms 调用。momentaryLufs：增益后瞬时响度（NaN/低于门限 = 无声）。
    public void Tick(double momentaryLufs)
    {
        if (!_o.Enabled) { Reset(); return; }

        bool silent = !double.IsFinite(momentaryLufs) || momentaryLufs < _o.SilenceGateLufs;
        if (silent) _silenceSec += _tickPeriod; else _silenceSec = 0;

        switch (State)
        {
            case SegmentState.Listening:
                // 尚无段（启动/旁路恢复后）：任何有声即视为第一段开始
                if (!silent) EnterActive();
                else if (_silenceSec >= _o.SilenceGapSec) State = SegmentState.Armed;
                break;
            case SegmentState.Armed:
                // 已确认 ≥N 秒静音：需超过门限 + 回差才认定“恢复有声”
                if (double.IsFinite(momentaryLufs) &&
                    momentaryLufs >= _o.SilenceGateLufs + _o.OnsetMarginDb)
                    EnterActive();
                break;
            case SegmentState.Active:
                if (!silent) _headSec += _tickPeriod;
                // 离开 Active（冻结，或静音直接再等新段）时未消费的段开始标记一并失效：
                // 否则陈旧标记会被误读成“又开始了一个新段”（短间歇/再静音后不应重调）
                if (_silenceSec >= _o.SilenceGapSec) { State = SegmentState.Armed; _startPending = false; }
                else if (_headSec >= _o.HeadWindowSec) { State = SegmentState.Frozen; _startPending = false; }
                break;
            case SegmentState.Frozen:
                if (_silenceSec >= _o.SilenceGapSec) State = SegmentState.Armed;
                break;
        }
    }

    private void EnterActive()
    {
        State = SegmentState.Active;
        _headSec = 0;
        _silenceSec = 0;
        _startPending = true;
    }
}
