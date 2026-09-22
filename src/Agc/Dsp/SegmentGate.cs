namespace Agc.Dsp;

/// 边界信号来源（供按来源过滤开关使用）
public enum SegmentBoundarySource { Smtc, AudioSession }

public enum SegmentState { Listening, Armed, Active, Frozen }

public sealed class SegmentGateOptions
{
    // 设置范围（SilenceGapSec 3–60s、SilenceGateLufs -80–-40）由设置窗（NumericUpDown 限界 +
    // 显示值 Math.Clamp）与 ConfigStore.Clamp（载入/保存）双层强制，UI 值不会以 0 灌入；
    // SegmentGate 构造函数只校验 options 非 null、tickPeriodSec > 0，不做范围钳制/校验——
    // 单测用 1s 间隙等范围外值做快速验证，范围语义属于设置层，勿在本类收窄而破坏测试口径。
    public bool Enabled = true;
    /// 静音持续 ≥ N 秒视为段边界（设置范围 3–60s）
    public double SilenceGapSec = 10.0;
    /// 静音电平门限（LUFS，设置范围 -80–-40）
    public double SilenceGateLufs = -60.0;
    /// 起始确认回差：超过门限 +5 dB 才算“恢复有声”（防门限附近抖动）
    public double OnsetMarginDb = 5.0;
    /// 段头活跃期时长（s）：内允许实时归位，到点冻结。
    /// 设计 §5 口径：T=5s 为常量、不进设置；此字段仅供测试/调参，勿暴露到设置 UI。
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
///   Armed 已确认 ≥N 秒静音、等待恢复（起始需越过门限+回差并持续 400ms 确认）；
///   Active 段头活跃期（只累计有声时间，起播缓冲静音不耗窗口）；
///   Frozen 增益冻结，直到静音 ≥N（→Armed）或外部边界事件。
public sealed class SegmentGate
{
    /// 起始确认持续（s）：设计 §3.1「+5 dB 回差持续 400ms，防抖」是固定行为参数（同 GainController.TransitionSec
    /// 先例），不进选项/设置——Armed 中瞬态（通知音/系统音效）单拍越线不得判新段。
    private const double OnsetConfirmSec = 0.4;
    /// 计时比较容差（s）：_silenceSec/_headSec 逐 tick 累加 _tickPeriod 有浮点误差（10 次 0.1 得
    /// 0.9999999999999999），无容差则「≥ N 秒」在恰等边界永不触发、实际退化为「≥ N+1 tick」
    /// （GainController.AtPositiveClamp 同因加 1e-6）；容差远小于 1 tick，不改变物理语义。
    private const double TimeEpsilonSec = 1e-6;

    private readonly SegmentGateOptions _o;
    private readonly double _tickPeriod;
    private double _silenceSec;
    private double _headSec;
    private double _onsetSec;
    private bool _startPending;
    private int _boundaryPending;

    public SegmentGate(SegmentGateOptions options, double tickPeriodSec = 0.1)
    {
        // 坏参数在构造即拦，不留到首次 Tick 才炸或静默退化：options 空引用迟早 NRE；
        // tickPeriodSec ≤ 0 让静音/段头计时累加失效（0 = 永不超时、负 = 反向走表）
        if (options == null) throw new ArgumentOutOfRangeException(nameof(options), "options 不能为空");
        if (tickPeriodSec <= 0) throw new ArgumentOutOfRangeException(nameof(tickPeriodSec), "tickPeriodSec 必须 > 0");
        _o = options;
        _tickPeriod = tickPeriodSec;
    }

    /// 运行期热改参数（设置窗保存时直写），Tick 每次现读。
    /// 线程契约：写方 = UI/控制线程（设置窗保存）；读方 = 控制线程 Tick（②③ NotifyBoundary 接线后
    /// 任意线程调用方亦现读同批字段）。x64 上各字段对齐的单读/单写不撕裂，但一次 Tick 内跨字段可能
    /// 混读新旧参数组——有意接受的良性竞态，后果有界（≤1 tick 的参数陈旧，至多多/少判一次边界），
    /// 故不加锁、不做不可变快照；有意区别于 Pipeline.cs 的 Volatile 公约，勿据此过度加锁。
    /// State / ConsumeSegmentStart 同口径：State 由控制线程写、UI 线程读为良性陈旧读（状态栏显示迟 ≤1
    /// 刷新周期无害）；_startPending 单写单读、机器字原子（同 x64 单读单写不撕裂），无需额外同步。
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
        _onsetSec = 0;
        _startPending = false;
        Interlocked.Exchange(ref _boundaryPending, 0);
    }

    /// 控制线程每 100ms 调用。momentaryLufs：增益后瞬时响度（NaN/低于门限 = 无声）。
    public void Tick(double momentaryLufs)
    {
        if (!_o.Enabled) { Reset(); return; }

        // NaN/非有限值视为无声——有意与 GainController 相反（那里 NaN < -70 为 false → 视为非静音）：
        // 门判的是「有没有声」，而 LoudnessMeter 预热期/空窗返回 NaN（无测量），宁可当无声计入静音；
        // 后人勿「统一两边 NaN 处理」而静默翻转段判定行为。
        bool silent = !double.IsFinite(momentaryLufs) || momentaryLufs < _o.SilenceGateLufs;

        // ②③ 边界事件：任意状态直接开新段（重开段头活跃期，不需要先静音）
        if (Interlocked.Exchange(ref _boundaryPending, 0) == 1) { EnterActive(); return; }

        if (silent) _silenceSec += _tickPeriod; else _silenceSec = 0;

        // 计时比较一律带 TimeEpsilonSec 容差（缘由见常量注释）：恰等边界不欠 1 tick
        switch (State)
        {
            case SegmentState.Listening:
                // 尚无段（启动/旁路恢复后）：任何有声即视为第一段开始
                if (!silent) EnterActive();
                else if (_silenceSec + TimeEpsilonSec >= _o.SilenceGapSec) State = SegmentState.Armed;
                break;
            case SegmentState.Armed:
                // 已确认 ≥N 秒静音：需超过门限 + 回差才认定“恢复有声”，且该起始条件须持续
                // OnsetConfirmSec（设计 §3.1 防抖）——单拍瞬态越线（通知音/系统音效）不判新段，
                // 条件中断即清零重新确认，不得跨瞬态拼接
                if (double.IsFinite(momentaryLufs) &&
                    momentaryLufs >= _o.SilenceGateLufs + _o.OnsetMarginDb)
                {
                    _onsetSec += _tickPeriod;
                    if (_onsetSec + TimeEpsilonSec >= OnsetConfirmSec) EnterActive();
                }
                else _onsetSec = 0;
                break;
            case SegmentState.Active:
                if (!silent) _headSec += _tickPeriod;
                // 离开 Active（冻结，或静音直接再等新段）时未消费的段开始标记一并失效：
                // 否则陈旧标记会被误读成“又开始了一个新段”（短间歇/再静音后不应重调）
                if (_silenceSec + TimeEpsilonSec >= _o.SilenceGapSec) { State = SegmentState.Armed; _startPending = false; }
                else if (_headSec + TimeEpsilonSec >= _o.HeadWindowSec) { State = SegmentState.Frozen; _startPending = false; }
                break;
            case SegmentState.Frozen:
                if (_silenceSec + TimeEpsilonSec >= _o.SilenceGapSec) State = SegmentState.Armed;
                break;
        }
    }

    /// 外部信号源（②SMTC / ③会话）报“新音频开始”；任意线程可调。
    /// 冲击吸收：窗口内的多次触发合并为一次（pending 标志，Tick 节拍消费）。
    public void NotifyBoundary(SegmentBoundarySource source)
    {
        if (!_o.Enabled) return;
        if (source == SegmentBoundarySource.Smtc && !_o.UseSmtc) return;
        if (source == SegmentBoundarySource.AudioSession && !_o.UseSessionEvents) return;
        Interlocked.Exchange(ref _boundaryPending, 1);
    }

    private void EnterActive()
    {
        State = SegmentState.Active;
        _headSec = 0;
        _silenceSec = 0;
        _onsetSec = 0;
        _startPending = true;
    }
}
