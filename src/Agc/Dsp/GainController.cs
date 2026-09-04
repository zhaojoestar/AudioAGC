namespace Agc.Dsp;

public sealed class GainControllerOptions
{
    public double TargetLufs = -16;
    public double SlowRateDbPerSec = 0.3;
    public double SourceSwitchRateDbPerSec = 1.0;
    public double SourceSwitchJumpLu = 5.0;
    public double SourceSwitchDurationSec = 3.0;
    public double MidToleranceLu = 3.0;
    public double MidRateDbPerSec = 20.0;
    /// 放大方向速率（recall/release）：内容由静转响的瞬时差 3s 窗内会被"压-放"循环放大为忽大忽小；
    /// 非对称(压快 20 / 放慢 1)使增益只迅速压峰、缓慢回升，内容自身 10dB 动态不再被放大（实机+仿真验证）
    public double MidReleaseRateDbPerSec = 1.0;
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

    public GainController(GainControllerOptions options, double tickPeriodSec = 0.1)
    {
        _o = options;
        _tickPeriod = tickPeriodSec;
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
    }

    public void SetTargetLufs(double lufs) => _o.TargetLufs = Math.Clamp(lufs, -30, -8);

    /// 以短时为基准的中速层修正：diff=0 时维持；速率非对称——需要压(diff<0)用 20 dB/s 快速回收，
    /// 需要放(diff>0)用 MidReleaseRateDbPerSec(默认 1)缓慢升起，避免 3s 测量窗的过冲-回弹极限环。
    private double MidRate(double diff) => diff < 0 ? _o.MidRateDbPerSec : _o.MidReleaseRateDbPerSec;

    public (double TargetDb, double MaxRateDbPerSec) Update(
        double momentaryLufs, double shortTermLufs, double integratedLufs, double elapsedSeconds)
    {
        double diff;
        double rate = _o.SlowRateDbPerSec;

        // 静音：连续 < -70 LUFS 持续 10s → 保持当前目标（零速率），并标记集成窗口重置
        // （NaN 与 -Inf 的处理：NaN < -70 为 false → 视为非静音；-Inf < -70 为 true → 静音）
        bool silent = momentaryLufs < _o.SilenceLufs;
        if (silent)
        {
            _silenceSeconds += _tickPeriod;
            if (_silenceSeconds >= _o.SilenceResetSec) _silenceResetPending = true;
            return (_currentTargetDb, 0.0);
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
                double preheatTarget = Math.Clamp(_currentTargetDb + diff, _o.MinGainDb, _o.MaxGainDb);
                _currentTargetDb = preheatTarget;
                return (preheatTarget, _o.SlowRateDbPerSec);
            }
            return (_currentTargetDb, rate);
        }

        // —— 常规层 ——
        if (double.IsFinite(integratedLufs))
            diff = _o.TargetLufs - integratedLufs;
        else if (double.IsFinite(shortTermLufs))
            diff = Math.Clamp(_o.TargetLufs - shortTermLufs, -_o.PreheatClampDb, _o.PreheatClampDb);
        else
            return (_currentTargetDb, rate);        // 尚无测量：维持现状

        // 中速层：|目标 − 短时| 超过 ±3 LU → 以短时为基准整体校正（覆盖而非叠加，防双计）。
        // 速率非对称（见 MidRate）：压快放慢，内容短时动态不被放大成"忽大忽小"。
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

        // 目标增益 = 当前增益 + 误差（闭环增量修正）：压下去再测，残余误差逐 tick 缩小直至收敛；
        // 若把误差直接当绝对值（旧实现），稳态停在 (目标-输入)/2（半修正），输出响度比目标高一截。
        double target = Math.Clamp(_currentTargetDb + diff, _o.MinGainDb, _o.MaxGainDb);

        // 正钳位计时（供 5 分钟提示）；脱离钳位清零
        if (target >= _o.MaxGainDb - 0.01) _clampSeconds += _tickPeriod; else _clampSeconds = 0;
        _currentTargetDb = target;
        return (target, rate);
    }
}
