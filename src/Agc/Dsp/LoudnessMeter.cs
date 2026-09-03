namespace Agc.Dsp;

public sealed class LoudnessMeter
{
    private const double AbsoluteGate = -70.0;   // LUFS
    private const double RelativeGateDrop = -10.0;
    private const int BlockMs = 400;
    private const int ShortTermBlocks = 3_000 / BlockMs;   // 7.5 → 8 块
    private const int IntegratedBlocks = 30_000 / BlockMs; // 75 块（滚动窗口）

    private readonly int _sampleRate;
    private readonly int _blockFrames;
    private readonly IKWeightingFilter _weighting;
    private readonly float[][] _kOut;      // 每通道一块的 K 加权输出
    private int _frameInBlock;
    private double _blockEnergy;           // 累积样本平方和（本块）
    private double[] _blockZ;              // 最近完成的块 z（环形）
    private int _blockIndex;
    private int _blockCount;

    private double _momentaryLufs = double.NaN;
    private double _shortTermLufs = double.NaN;
    private double _integratedLufs = double.NaN;
    private bool _silentBlock;

    public LoudnessMeter(IKWeightingFilter weighting, int sampleRate = 48000)
    {
        _weighting = weighting;
        _sampleRate = sampleRate;
        _blockFrames = sampleRate * BlockMs / 1000;
        _kOut = new float[2][];
        _kOut[0] = new float[_blockFrames];
        _kOut[1] = new float[_blockFrames];
        _blockZ = new double[IntegratedBlocks];
    }

    public double MomentaryLUFS => _momentaryLufs;
    public double ShortTermLUFS => _shortTermLufs;
    public double IntegratedLUFS => _integratedLufs;
    public bool IsSilentBlock => _silentBlock;

    public void Process(float[][] channels, int frameCount)
    {
        foreach (var ch in channels)
            if (ch == null) throw new ArgumentNullException();
        _weighting.Process(channels, frameCount);

        int pos = 0;
        while (pos < frameCount)
        {
            int take = Math.Min(_blockFrames - _frameInBlock, frameCount - pos);
            for (int c = 0; c < 2; c++)
                Array.Copy(channels[c], pos, _kOut[c], _frameInBlock, take);
            for (int i = 0; i < take; i++)
            {
                double s = _kOut[0][_frameInBlock + i];
                _blockEnergy += s * s;
                s = _kOut[1][_frameInBlock + i];
                _blockEnergy += s * s;             // 立体声权重 1、1 → 两通道直接求和
            }
            _frameInBlock += take;
            pos += take;
            if (_frameInBlock == _blockFrames)
            {
                CompleteBlock();
                _frameInBlock = 0;
                _blockEnergy = 0;
            }
        }
    }

    private void CompleteBlock()
    {
        // z = wL·zL + wR·zR（w=1，已并入 _blockEnergy）；BLOCK 能量已除以 N？
        // BS.1770：z_i = 每通道 块内样本平方和 / N；z = Σ Gi·zi。此处 _blockEnergy/N 即为 z。
        double z = _blockEnergy / _blockFrames;
        _momentaryLufs = z > 0 ? -0.691 + 10 * Math.Log10(z) : double.NegativeInfinity;
        _silentBlock = z <= Math.Pow(10, AbsoluteGate / 10);

        _blockZ[_blockIndex] = z;
        _blockIndex = (_blockIndex + 1) % _blockZ.Length;
        _blockCount = Math.Min(_blockCount + 1, _blockZ.Length);

        var st = MeanOfRecentBlocks(Math.Min(ShortTermBlocks, _blockCount));
        _shortTermLufs = st is double v && double.IsFinite(v) ? v : double.NaN;
        _integratedLufs = ComputeIntegrated();
    }

    private double? MeanOfRecentBlocks(int count)
    {
        double sum = 0; int n = 0;
        for (int i = 0; i < count; i++)
        {
            var z = _blockZ[(_blockIndex - 1 - i + _blockZ.Length) % _blockZ.Length];
            if (z <= 0) continue;
            sum += z; n++;
        }
        return n > 0 ? -0.691 + 10 * Math.Log10(sum / n) : null;
    }

    private double ComputeIntegrated()
    {
        var recent = BlockValues();          // 环形窗内所有块 z [0..N]
        if (recent.Length == 0) return double.NaN;

        // 绝对门限（z 域）：-0.691 + 10log10(z) ≥ -70 → z ≥ 10^((-70+0.691)/10)
        double zAbs = Math.Pow(10, (AbsoluteGate + 0.691) / 10);
        var gated = recent.Where(z => z >= zAbs).ToArray();
        if (gated.Length == 0) return double.NaN;

        // 相对门限（BS.1770-4 两步门限）：
        // 步骤 1：有声块的响度均值 Lmean = -0.691 + 10log10(mean(z_gated))
        // 步骤 2：z ≥ 10^((Lmean - 10 + 0.691)/10) 的块保留
        double zMean = gated.Sum() / gated.Length;
        double lMean = -0.691 + 10 * Math.Log10(zMean);
        double zRel = Math.Pow(10, (lMean - 10 + 0.691) / 10);
        var final = gated.Where(z => z >= zRel).ToArray();
        if (final.Length == 0) return double.NaN;

        return -0.691 + 10 * Math.Log10(final.Sum() / final.Length);
    }

    private double[] BlockValues()
    {
        var list = new double[_blockCount];
        for (int i = 0; i < _blockCount; i++)
            list[i] = _blockZ[(_blockIndex - 1 - i + _blockZ.Length) % _blockZ.Length];
        return list;
    }

    public void ResetIntegrated()
    {
        _blockIndex = 0; _blockCount = 0;
        Array.Clear(_blockZ);
        _integratedLufs = double.NaN;
    }
}
