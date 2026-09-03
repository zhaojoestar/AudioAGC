namespace Agc.Dsp;

/// BS.1770-4 Annex 1：48 kHz 下 K 加权的两组双二阶系数
public static class DspConstants
{
    public const double ShelfB0 = 1.53512485958697;
    public const double ShelfB1 = -2.69169618940638;
    public const double ShelfB2 = 1.19839281085285;
    public const double ShelfA1 = -1.69065929318241;
    public const double ShelfA2 = 0.73248077421585;

    public const double RlbB0 = 1.0;
    public const double RlbB1 = -2.0;
    public const double RlbB2 = 1.0;
    public const double RlbA1 = -1.99004745483398;
    public const double RlbA2 = 0.99007225036621;
}
