namespace Agc.Dsp;

public struct PipelineStats
{
    public double MomentaryLufs, ShortTermLufs, IntegratedLufs, GainDb, TargetDb, OutputGainDb;
    public bool Enabled, AtPositiveClamp, IsSilent, Muted;
    public SegmentState SegmentState;
}

public sealed class Pipeline
{
    private readonly LoudnessMeter _meter;
    private readonly GainController _controller;
    private readonly GainSmoother _smoother;
    private readonly PeakLimiter _limiter;
    private readonly SegmentGate _gate;
    private readonly double _tickPeriod;
    private readonly GainSmoother _volumeSmoother = new();   // 用户输出增益平滑（固定 48k）
    private const double VolumeRampDbPerSec = 200.0;         // 14 dB ≈ 70 ms，避免滑块步进咔哒

    // 跨线程共享（音频线程写/读、控制线程写），一律用 Volatile 操作
    private bool _enabled = true;
    private bool _muted;
    private double _outputGainDb;
    private double _targetDb;
    private double _maxRateDbPerSec;
    private double _elapsed;
    private double _snapMomentary, _snapShort, _snapIntegrated, _snapGain, _snapTarget;
    private bool _snapClamp, _snapSilent;
    private int _snapSegmentState;

    public Pipeline(LoudnessMeter meter, GainController controller, GainSmoother smoother,
        PeakLimiter limiter, SegmentGate gate)
    {
        _meter = meter; _controller = controller; _smoother = smoother; _limiter = limiter;
        _gate = gate;
        _tickPeriod = 0.1;
    }

    /// 设置窗热改分段参数用（SegmentGateOptions 直写）
    public SegmentGate Gate => _gate;

    /// 外部边界信号（②SMTC / ③会话）：任意线程可调，Tick 节拍消费（冲击吸收在 gate 内）
    public void NotifySegmentBoundary(SegmentBoundarySource source) => _gate.NotifyBoundary(source);

    public bool Enabled
    {
        get => Volatile.Read(ref _enabled);
        set
        {
            Volatile.Write(ref _enabled, value);
            if (value) ResetAfterBypass();
        }
    }

    // —— 音频回调线程 ——
    public void Process(float[][] channels, int frameCount)
    {
        if (Volatile.Read(ref _muted))
        {
            // 静音：输出全零（仍写环 → 渲染端拿到静音），不测响度、不动增益
            for (int c = 0; c < channels.Length; c++)
                Array.Clear(channels[c], 0, frameCount);
            return;
        }
        double volumeDb = Volatile.Read(ref _outputGainDb);

        if (!Volatile.Read(ref _enabled))
        {
            _smoother.Reset();     // 旁路：AGC 不施加增益；用户音量与峰值保护仍生效
            _volumeSmoother.Apply(channels, frameCount, volumeDb, VolumeRampDbPerSec);
            _limiter.Process(channels, frameCount);
            return;
        }

        _smoother.Apply(channels, frameCount, Volatile.Read(ref _targetDb), Volatile.Read(ref _maxRateDbPerSec));
        _meter.Process(channels, frameCount);   // 闭环：测量点在用户音量之前
        _volumeSmoother.Apply(channels, frameCount, volumeDb, VolumeRampDbPerSec);
        _limiter.Process(channels, frameCount); // 最后限幅（在用户音量之后）
        Volatile.Write(ref _snapGain, _smoother.CurrentGainDb);
        Volatile.Write(ref _snapTarget, Volatile.Read(ref _targetDb));
        Volatile.Write(ref _snapMomentary, _meter.MomentaryLUFS);
        Volatile.Write(ref _snapShort, _meter.ShortTermLUFS);
        Volatile.Write(ref _snapIntegrated, _meter.IntegratedLUFS);
        Volatile.Write(ref _snapClamp, _controller.AtPositiveClamp);
        Volatile.Write(ref _snapSilent, _meter.IsSilentBlock);
    }

    // —— 控制线程（每 100ms） ——
    public void Tick()
    {
        if (!Volatile.Read(ref _enabled)) return;
        _elapsed += _tickPeriod;

        // 分段模式：段状态机先行。Active（段头活跃期）→ 实时归位；其余状态冻结。
        // gate 禁用（实时模式）时 State 恒 Listening 且 Enabled=false → frozenHold=false，
        // 控制器行为与旧实时模式逐条一致。
        _gate.Tick(_meter.MomentaryLUFS);
        if (_gate.ConsumeSegmentStart())
        {
            _meter.ResetIntegrated();   // 新段：清掉上一段内容的集成基准，避免陈旧基准误配增益
        }
        bool frozenHold = _gate.Enabled && _gate.State != SegmentState.Active;
        Volatile.Write(ref _snapSegmentState, (int)_gate.State);

        // 传入实际生效增益（GainSmoother 当前值）作为闭环基准，而非控制器内部指令：
        // 指令与实际经速率限幅解耦，以指令为基准会 windup 到 ±15 轨（实机律动→忽大忽小根因）
        var (target, rate) = _controller.Update(
            _meter.MomentaryLUFS, _meter.ShortTermLUFS, _meter.IntegratedLUFS,
            _smoother.CurrentGainDb, _elapsed, frozenHold);
        if (_controller.ConsumeSilenceReset())
        {
            _meter.ResetIntegrated();
        }
        Volatile.Write(ref _targetDb, target);
        Volatile.Write(ref _maxRateDbPerSec, rate);
    }

    public void SetTargetLufs(double lufs) => _controller.SetTargetLufs(lufs);

    /// 系统音量映射后的独立输出增益（dB，AGC 之后、限幅之前）。不参与 AGC 闭环。
    public void SetOutputGainDb(double db)
    {
        if (!double.IsFinite(db)) db = 0.0;
        Volatile.Write(ref _outputGainDb, Math.Clamp(db, -60.0, 12.0));
    }

    /// 静音：输出全零（系统音量 0%/静音）；恢复时从零增益+干净集成窗重新起步，避免爆音/旧基准拖尾
    public void SetMute(bool m)
    {
        bool was = Volatile.Read(ref _muted);
        Volatile.Write(ref _muted, m);
        if (was && !m) ResetAfterBypass();
    }

    public PipelineStats Snapshot() => new()
    {
        MomentaryLufs = Volatile.Read(ref _snapMomentary),
        ShortTermLufs = Volatile.Read(ref _snapShort),
        IntegratedLufs = Volatile.Read(ref _snapIntegrated),
        GainDb = Volatile.Read(ref _snapGain),
        TargetDb = Volatile.Read(ref _snapTarget),
        OutputGainDb = _volumeSmoother.CurrentGainDb,
        Enabled = Volatile.Read(ref _enabled),
        AtPositiveClamp = Volatile.Read(ref _snapClamp),
        IsSilent = Volatile.Read(ref _snapSilent),
        Muted = Volatile.Read(ref _muted),
        SegmentState = (SegmentState)Volatile.Read(ref _snapSegmentState)
    };

    public void ResetAfterBypass()
    {
        _smoother.Reset();
        _controller.Reset();
        _meter.ResetIntegrated();
        _gate.Reset();
    }
}
