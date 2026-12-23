namespace Agc.Dsp;

/// 系统音量百分比 ↔ 独立输出增益（相对 50% 基准，dB）。
/// 保留旧刻度：0% 静音；1-50% → -14..0 dB；50-100% → 0..+8 dB。
/// 该增益在 AGC 归一之后、限幅之前叠加，不占用 AGC 的内容归一增益（正向无上限，仅保留 -15 dB 压制上限）。
public static class UserVolumeCurve
{
    public static bool IsMute(int percent) => percent <= 0;

    /// 返回相对 50% 的输出增益（dB）。0% 返回 -14（实际由静音态控制）。
    public static double ToGainDb(int percent)
    {
        double p = Math.Clamp(percent, 0, 100);
        return p <= 50 ? -14.0 + (p / 50.0) * 14.0 : ((p - 50.0) / 50.0) * 8.0;
    }

    /// 名义绝对响度（仅展示）：基准归一目标 + 输出增益。
    public static double ToNominalLufs(int percent, double baseLufs) => baseLufs + ToGainDb(percent);
}
