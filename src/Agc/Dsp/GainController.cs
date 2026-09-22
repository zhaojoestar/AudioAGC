namespace Agc.Dsp;

public sealed class GainControllerOptions
{
    public double TargetLufs = -16;
    public double SlowRateDbPerSec = 0.3;
    public double SourceSwitchRateDbPerSec = 1.0;
    public double SourceSwitchJumpLu = 5.0;
    public double SourceSwitchDurationSec = 3.0;
    public double MidToleranceLu = 3.0;
    /// 中速层速率（dB/s）。约束：过冲 ≈ 速率 × 测量窗滞(短时 3.2s 窗 ≈1.6-2s)。
    /// 20 dB/s → 过冲 32-40 dB，会瞬时砸到 ±15 轨并触发内部指令 rail-pinning（= 实测"忽大忽小"极限环）。
    /// 2 dB/s → 过冲 ≤4 LU，与容差(3 LU)同量级；攻击与释放同预算，分段切换不朝单方向累积。
    public double MidRateDbPerSec = 2.0;
    /// 释放与攻击同预算（2，见上）。过慢会在静段残留 8+ LU 欠响（实机同段观测）。
    public double MidReleaseRateDbPerSec = 2.0;
    public double MaxGainDb = 15.0;
    public double MinGainDb = -15.0;
    public double PreheatDurationSec = 30.0;
    public double PreheatClampDb = 6.0;
    public double SilenceLufs = -70.0;
    public double SilenceResetSec = 10.0;
    public double ClampNotifySec = 300.0;
}

public sealed class GainController
{
    private readonly GainControllerOptions _o;
    private readonly double _tickPeriod;
    private double _currentTargetDb;
    private double _silenceSeconds, _jumpSeconds, _clampSeconds;
    private bool _silenceResetPending;
    private double _lastTargetLufs;          // 最近一次生效目标（检测用户目标变化）
    private double _transitionUntil = -1;    // 目标变化后的快速跟随窗口（秒）
    private const double TransitionSec = 5.0;
    /// 用户拖动音量（目标变化）的跟随速率上限：13 LU 的改变约 1.6s 到位（保持 ≤2s 的用户可感知要求）。
    /// 实测物理极限：任何反馈速率 × 测量窗滞都得留余量；8 dB/s vs 3.2s 窗 → 过冲 ≤16 LU，
    /// 但这是用户主动操作，未到位区间由 2 dB/s 释放收回，用户感知为"跟手"而非忽大忽小。
    private const double TransitionRateDbPerSec = 8.0;

    public GainController(GainControllerOptions options, double tickPeriodSec = 0.1)
    {
        _o = options;
        _tickPeriod = tickPeriodSec;
        _lastTargetLufs = options.TargetLufs;
    }

    // 注：计划原为 _clampSeconds >= _o.ClampNotifySec；3000 次累加 0.1s 因浮点误差得 299.9999999999997 < 300，
    // 恰在边界（tick×3000 = 名义 300.0s）时不触发，故加 1e-6 容差（远小于 1 tick，不改变物理语义）
    public bool AtPositiveClamp => _clampSeconds + 1e-6 >= _o.ClampNotifySec;

    /// 静音≥10s 时返回 true 一次（Pipeline 据此调用 meter.ResetIntegrated()）
    public bool ConsumeSilenceReset()
    {
        var v = _silenceResetPending;
        _silenceResetPending = false;
        return v;
    }

    public void Reset()
    {
        _currentTargetDb = 0;
        _silenceSeconds = 0; _jumpSeconds = 0; _clampSeconds = 0;
        _silenceResetPending = false;
        _transitionUntil = -1;
        _lastTargetLufs = _o.TargetLufs;
    }

    public void SetTargetLufs(double lufs) => _o.TargetLufs = Math.Clamp(lufs, -30, -8);

    /// 以短时为基准的中速层修正：diff=0 时维持；速率略不对称——压(diff<0)用 MidRateDbPerSec，
    /// 放(diff>0)用 MidReleaseRateDbPerSec；预算相近（2/2），内容分段切换不朝一个方向累积。
    private double MidRate(double diff) => diff < 0 ? _o.MidRateDbPerSec : _o.MidReleaseRateDbPerSec;

    /// 闭环以**实际生效增益**（GainSmoother 当前值）为基准而不是内部指令：
    /// 指令轨与实际轨经速率限幅分离，若以内部指令做基准，指令先飙到 ±15 轨（实机
    /// gainT=+15 持续 36/51 样本且实际 gain 只到 -6）——那是积分 windup，内容切换时
    /// 指令再反打 -15，形成"忽大忽小"极限环。以实际增益做基准时状态即被限幅器钳住，
    /// 不 windup，过冲≈速率×窗滞（≤12 LU）也由 PeakLimiter 兜底。
    public (double TargetDb, double MaxRateDbPerSec) Update(
        double momentaryLufs, double shortTermLufs, double integratedLufs,
        double actualGainDb, double elapsedSeconds, bool frozenHold = false)
    {
        double diff;
        double rate = _o.SlowRateDbPerSec;
        double current = double.IsFinite(actualGainDb) ? actualGainDb : _currentTargetDb;

        // 用户目标变化（拖动系统音量滑块 → SetTargetLufs 每次新值）：开一个快速跟随窗口。
        // 实机证实 VB-Cable 端点音量对输入信号无衰减（探针差 0.0 dB），滑块唯一作用通道是
        // 目标映射；若跟随速率仍被非对称 1 dB/s 释放限死，用户拖动就"没有区别"。
        if (_o.TargetLufs != _lastTargetLufs)
        {
            _lastTargetLufs = _o.TargetLufs;
            _transitionUntil = elapsedSeconds + TransitionSec;
        }

        // 分段模式冻结期：目标锁死在当前实际增益、速率 0（内容响度波动不驱动增益）。
        // 唯一例外：用户目标变化（拖系统音量）后的快速跟随窗口内照常调整——用户指令必须
        // 跟手；窗口到期自动重新冻结。
        if (frozenHold && elapsedSeconds >= _transitionUntil)
            return (current, 0.0);

        // 静音：连续 < -70 LUFS 持续 10s → 保持当前增益（零速率），并标记集成窗口重置
        // （NaN 与 -Inf 的处理：NaN < -70 为 false → 视为非静音；-Inf < -70 为 true → 静音）
        bool silent = momentaryLufs < _o.SilenceLufs;
        if (silent)
        {
            _silenceSeconds += _tickPeriod;
            if (_silenceSeconds >= _o.SilenceResetSec) _silenceResetPending = true;
            return (current, 0.0);
        }
        _silenceSeconds = 0;

        // —— 预热期（<30s）：基准只能用短时，钳位 ±6 LU ——
        if (elapsedSeconds < _o.PreheatDurationSec)
        {
            if (double.IsFinite(shortTermLufs))
            {
                diff = Math.Clamp(_o.TargetLufs - shortTermLufs, -_o.PreheatClampDb, _o.PreheatClampDb);
                // 预热期内不触发中速层（基准本身即短时，避免叠加双计）
                // 目标增益 = 当前增益 + 误差（闭环增量修正；下同，diff 是残差不是绝对值）
                double preheatTarget = Math.Clamp(current + diff, _o.MinGainDb, _o.MaxGainDb);
                return (preheatTarget, _o.SlowRateDbPerSec);
            }
            return (current, rate);
        }

        // —— 常规层 ——
        if (double.IsFinite(integratedLufs))
            diff = _o.TargetLufs - integratedLufs;
        else if (double.IsFinite(shortTermLufs))
            diff = Math.Clamp(_o.TargetLufs - shortTermLufs, -_o.PreheatClampDb, _o.PreheatClampDb);
        else
            return (current, rate);             // 尚无测量：维持现状

        // 中速层：|目标 − 短时| 超过 ±3 LU → 以短时为基准整体校正（覆盖而非叠加，防双计）。
        // 用户拖音量（目标变化窗口内）不检查容差：误差是人为知情的（目标刚变），全程用快速率，
        // 不然会剩最后 ±3 LU 落入慢层爬行（0.3 dB/s），用户感知"拖了没反应"。
        bool inTransition = elapsedSeconds < _transitionUntil;
        if (double.IsFinite(shortTermLufs) &&
            (inTransition || Math.Abs(_o.TargetLufs - shortTermLufs) > _o.MidToleranceLu))
        {
            diff = _o.TargetLufs - shortTermLufs;
            rate = MidRate(diff);
            if (inTransition) rate = Math.Max(rate, TransitionRateDbPerSec);
        }
        // 源切换：未触发中速层，但短时甩离集成基准 >5 LU 持续 3s → 放宽到 1 dB/s 加速重校准
        else if (double.IsFinite(shortTermLufs) && double.IsFinite(integratedLufs) &&
                 Math.Abs(shortTermLufs - integratedLufs) > _o.SourceSwitchJumpLu)
        {
            _jumpSeconds += _tickPeriod;
            if (_jumpSeconds >= _o.SourceSwitchDurationSec) rate = _o.SourceSwitchRateDbPerSec;
        }
        else
            _jumpSeconds = 0;

        // 目标增益 = 当前(实际)增益 + 误差（闭环增量修正）：压下去再测，残余误差逐 tick 缩小直至收敛；
        // 若把误差直接当绝对值（旧实现），稳态停在 (目标-输入)/2（半修正），输出响度比目标高一截。
        double target = Math.Clamp(current + diff, _o.MinGainDb, _o.MaxGainDb);

        // 正钳位计时（供 5 分钟提示）；脱离钳位清零
        if (target >= _o.MaxGainDb - 0.01) _clampSeconds += _tickPeriod; else _clampSeconds = 0;
        _currentTargetDb = target;
        return (target, rate);
    }
}
