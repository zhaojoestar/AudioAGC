namespace Agc.Dsp;

/// BS.1770-4 K 加权（48kHz）：高频搁架（预滤波）→ 低频高通（RLB），逐通道独立
public sealed class KWeighting : IKWeightingFilter
{
    private readonly Biquad[] _preFilters;
    private readonly Biquad[] _rlbFilters;

    public KWeighting()
    {
        _preFilters = new Biquad[2];
        _rlbFilters = new Biquad[2];
        for (int c = 0; c < 2; c++)
        {
            _preFilters[c] = new Biquad(DspConstants.ShelfB0, DspConstants.ShelfB1,
                DspConstants.ShelfB2, DspConstants.ShelfA1, DspConstants.ShelfA2);
            _rlbFilters[c] = new Biquad(DspConstants.RlbB0, DspConstants.RlbB1,
                DspConstants.RlbB2, DspConstants.RlbA1, DspConstants.RlbA2);
        }
    }

    public void Process(float[][] channels, int frameCount)
    {
        for (int c = 0; c < channels.Length; c++)
        {
            var pre = _preFilters[c];
            var rlb = _rlbFilters[c];
            var buf = channels[c];
            for (int i = 0; i < frameCount; i++)
                buf[i] = rlb.Process(pre.Process(buf[i]));
        }
    }

    public void Reset()
    {
        foreach (var f in _preFilters) f.Reset();
        foreach (var f in _rlbFilters) f.Reset();
    }
}
