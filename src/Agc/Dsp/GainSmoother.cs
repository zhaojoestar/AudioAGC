namespace Agc.Dsp;

public sealed class GainSmoother
{
    private readonly int _sampleRate;
    private double _gainDb;      // 当前增益（dB，线性域随后每样本换算）
    private double _targetDb;

    public GainSmoother(int sampleRate = 48000) { _sampleRate = sampleRate; }

    /// 控制线程读（Pipeline.Tick 用真值做闭环基准）；音频线程每样本写，读侧 Volatile 防撕裂
    public double CurrentGainDb => Volatile.Read(ref _gainDb);

    public void Reset() { _gainDb = 0; _targetDb = 0; }

    public void Apply(float[][] channels, int frameCount, double targetDb, double maxRateDbPerSec)
    {
        _targetDb = targetDb;
        double maxStepDb = maxRateDbPerSec / _sampleRate;      // 每样本最大变化
        double incDb = maxRateDbPerSec / _sampleRate;          // 单位换算
        for (int i = 0; i < frameCount; i++)
        {
            double diff = _targetDb - _gainDb;
            double d = Math.Clamp(diff, -Math.Abs(incDb), Math.Abs(incDb));
            _gainDb += d;
            double gainLinear = Math.Pow(10, _gainDb / 20);
            for (int c = 0; c < channels.Length; c++)
                channels[c][i] *= (float)gainLinear;
        }
    }
}
