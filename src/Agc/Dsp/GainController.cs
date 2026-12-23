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
    /// 20 dB/s → 过冲 32-40 dB，会瞬时砸到压制下限轨并触发内部指令 rail-pinning（= 实测"忽大忽小"极限环）。
    /// 2 dB/s → 过冲 ≤4 LU，与容差(3 LU)同量级；攻击与释放同预算，分段切换不朝单方向累积。
    public double MidRateDbPerSec = 2.0;
    /// 释放与攻击同预算（2，见上）。过慢会在静段残留 8+ LU 欠响（实机同段观测）。
    public double MidReleaseRateDbPerSec = 2.0;
    /// 压制上限（负向）；正向提升不设上限（实际边界由 SilenceLufs 静音门限决定）。
    public double MinGainDb = -15.0;
    public double PreheatDurationSec = 30.0;
    public double PreheatClampDb = 6.0;
    public double SilenceLufs = -70.0;
    public double SilenceResetSec = 10.0;
    /// 瞬时输出超过目标该 dB 数时触发安全下行（快速降增益）。
    public double SafetyDownOverDb = 12.0;
    /// 安全下行速率（dB/s）。
    public double SafetyDownRateDbPerSec = 20.0;
}

public sealed class GainController
{
    private readonly GainControllerOptions _o;
    private readonly double _tickPeriod;
    private double _currentTargetDb;
    private double _silenceSeconds, _jumpSeconds;
    private bool _silenceResetPending;
    private bool _safetyRecovery;

    public GainController(GainControllerOptions options, double tickPeriodSec = 0.1)
    {
        _o = options;
        _tickPeriod = tickPeriodSec;
    }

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
        _silenceSeconds = 0; _jumpSeconds = 0;
        _silenceResetPending = false;
        _safetyRecovery = false;
    }

    public void SetTargetLufs(double lufs) => _o.TargetLufs = Math.Clamp(lufs, -30, -8);

    /// 以短时为基准的中速层修正：diff=0 时维持；速率略不对称——压(diff<0)用 MidRateDbPerSec，
    /// 放(diff>0)用 MidReleaseRateDbPerSec；预算相近（2/2），内容分段切换不朝一个方向累积。
    private double MidRate(double diff) => diff < 0 ? _o.MidRateDbPerSec : _o.MidReleaseRateDbPerSec;

    /// 闭环以**实际生效增益**（GainSmoother 当前值）为基准而不是内部指令：
    /// 指令轨与实际轨经速率限幅分离，若以内部指令做基准，指令会先冲到限幅轨/大幅过冲
    /// （历史实机 gainT 长期贴轨而实际 gain 远未到位）——那是积分 windup，内容切换时
    /// 指令再反打，形成"忽大忽小"极限环。以实际增益做基准时状态即被限幅器钳住，
    /// 不 windup，过冲≈速率×窗滞（≤12 LU）也由 PeakLimiter 兜底。
    public (double TargetDb, double MaxRateDbPerSec) Update(
        double momentaryLufs, double shortTermLufs, double integratedLufs,
        double actualGainDb, double elapsedSeconds, bool frozenHold = false)
    {
        double diff;
        double rate = _o.SlowRateDbPerSec;
        double current = double.IsFinite(actualGainDb) ? actualGainDb : _currentTargetDb;

        if (!frozenHold)
            _safetyRecovery = false;

        // 安全快速下行：极轻内容积累高增益后源突然变响时，按 400ms 瞬时响度立刻回压；
        // 优先于分段冻结/预热/常规三层，避免限幅器长时间顶在 -1 dBFS。
        if (double.IsFinite(momentaryLufs) &&
            momentaryLufs - _o.TargetLufs > _o.SafetyDownOverDb)
        {
            double safeTarget = Math.Max(current + (_o.TargetLufs - momentaryLufs), _o.MinGainDb);
            if (frozenHold)
                _safetyRecovery = true;
            return (safeTarget, _o.SafetyDownRateDbPerSec);
        }

        // 冻结期内触发安全下行后进入恢复期：只要短时还没回到目标 ±3 LU，就继续用常规
        // 三层恢复增益；安全下行本身保持待命（瞬时过冲仍可再次触发）。
        if (_safetyRecovery && double.IsFinite(shortTermLufs) &&
            Math.Abs(_o.TargetLufs - shortTermLufs) <= _o.MidToleranceLu)
            _safetyRecovery = false;

        // 分段模式冻结期：仅当集成基线已知且在目标 ±3 LU 内时保持；
        // 基线未知（NaN/Inf）或偏差更大时允许继续校正，否则极轻内容会被段头限制卡住。
        // 恢复期（安全下行后短时尚未回稳）跳过冻结，直到短时回到 ±3 LU 后重新冻结。
        if (frozenHold && !_safetyRecovery && double.IsFinite(integratedLufs) &&
            Math.Abs(_o.TargetLufs - integratedLufs) <= _o.MidToleranceLu)
            return (current, 0.0);

        // 静音：源电平估计连续 < -70 LUFS 持续 10s → 保持当前增益（零速率），并标记集成窗口重置
        // （NaN 与 -Inf 的处理：NaN < -70 为 false → 视为非静音；-Inf < -70 为 true → 静音）
        // 源估算 = 增益后测量 − AGC 实际增益，防止高增益建立后继续放大近静音源。
        double sourceLufs = double.IsFinite(momentaryLufs) && double.IsFinite(current)
            ? momentaryLufs - current
            : momentaryLufs;
        bool silent = sourceLufs < _o.SilenceLufs;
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
                double preheatTarget = Math.Max(current + diff, _o.MinGainDb);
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
        if (double.IsFinite(shortTermLufs) &&
            Math.Abs(_o.TargetLufs - shortTermLufs) > _o.MidToleranceLu)
        {
            diff = _o.TargetLufs - shortTermLufs;
            rate = MidRate(diff);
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
        double target = Math.Max(current + diff, _o.MinGainDb);
        _currentTargetDb = target;
        return (target, rate);
    }
}
