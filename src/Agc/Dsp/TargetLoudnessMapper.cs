namespace Agc.Dsp;

/// 目标响度百分比 ↔ LUFS 分段线性映射（用户可见语义）。
/// 0% = 静音（单独状态）；1-50% → -30..-16 LUFS（每档 0.28 LU）；50-100% → -16..-8 LUFS（每档 0.16 LU）。
public static class TargetLoudnessMapper
{
    /// 0% → 静音：pipeline 输出全零（真正的"没声音"），而非压到 -30 LUFS
    public static bool IsMute(int percent) => percent <= 0;

    /// 百分比 → 目标响度（LUFS）。0% 返回 -30（仅作配置占位，实际静音由 Muted 态控制）。
    public static double ToLufs(int percent)
    {
        double p = Math.Clamp(percent, 0, 100);
        return p <= 50 ? -30 + (p / 50.0) * 14 : -16 + ((p - 50) / 50.0) * 8;
    }

    /// 目标响度（LUFS）→ 百分比（四舍五入）。
    public static int ToPercent(double lufs)
    {
        double l = Math.Clamp(lufs, -30, -8);
        return (int)Math.Round(l <= -16 ? 50 * (l + 30) / 14 : 50 + 50 * (l + 16) / 8);
    }
}
