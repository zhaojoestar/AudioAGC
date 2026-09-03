namespace Agc.Dsp;

public sealed class PeakLimiter
{
    private readonly int _sampleRate;
    private readonly double _thresholdLinear;   // 10^(th/20)
    private readonly int _lookaheadFrames;
    private readonly double _releaseCoeff;      // 每样本释放系数
    private readonly float[] _delayL;
    private readonly float[] _delayR;
    private int _delayPos;
    private double _gainLinear = 1.0;           // 平滑增益
    private double _maxReductionDb;

    public PeakLimiter(int sampleRate = 48000, double thresholdDb = -1.0, int lookaheadMs = 10, int releaseMs = 50)
    {
        _sampleRate = sampleRate;
        _thresholdLinear = Math.Pow(10, thresholdDb / 20);
        _lookaheadFrames = sampleRate * lookaheadMs / 1000;
        _releaseCoeff = Math.Exp(-1.0 / (sampleRate * releaseMs / 1000.0));
        _delayL = new float[_lookaheadFrames];
        _delayR = new float[_lookaheadFrames];
    }

    public double MaxReductionDb => _maxReductionDb;

    /// 当前瞬时压制量（dB）——用于测试"释放后恢复"断言
    public double CurrentReductionDb => -20 * Math.Log10(_gainLinear + 1e-12);

    public void Process(float[][] channels, int frameCount)
    {
        double maxReduction = 0;
        for (int i = 0; i < frameCount; i++)
        {
            float inL = channels[0][i], inR = channels[1][i];

            // 把当前样本写进环形缓冲（信号整体延迟 lookaheadFrames）
            _delayL[_delayPos] = inL;
            _delayR[_delayPos] = inR;

            // 包络：扫描延迟窗（含当前+未来写入位置）——"看前 10ms"
            double env = 0;
            for (int k = 0; k < _lookaheadFrames; k++)
            {
                int pos = (_delayPos - k + _lookaheadFrames) % _lookaheadFrames;
                env = Math.Max(env, Math.Abs(_delayL[pos]));
                env = Math.Max(env, Math.Abs(_delayR[pos]));
            }

            // 输出延迟样本（对应回 i 时刻之前 lookahead 的内容）
            int outPos = (_delayPos + 1) % _lookaheadFrames;
            float outL = _delayL[outPos];
            float outR = _delayR[outPos];

            double target = 1.0;
            if (env > _thresholdLinear) target = _thresholdLinear / env;
            if (target < _gainLinear) _gainLinear = target;          // 立即压
            else _gainLinear = _releaseCoeff * _gainLinear + (1 - _releaseCoeff) * Math.Max(target, _gainLinear);

            channels[0][i] = (float)(outL * _gainLinear);
            channels[1][i] = (float)(outR * _gainLinear);
            double reduction = -20 * Math.Log10(_gainLinear + 1e-12);
            maxReduction = Math.Max(maxReduction, reduction);
            _delayPos = (_delayPos + 1) % _lookaheadFrames;
        }
        _maxReductionDb = Math.Max(_maxReductionDb, maxReduction);
    }
}
