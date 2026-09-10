using NAudio.Wave;

namespace Agc.Audio;

/// Extensible 格式的 SubFormat GUID 00000003-0000-0010-8000-00AA00389B71 = KSDATAFORMAT_SUBTYPE_IEEE_FLOAT。
/// NAudio 的 WaveFormat.Encoding 对多数设备返回 Extensible 而非 IeeeFloat（即使实际是 float 数据），
/// 仅按 Encoding 判定会把 float32 的位模式当作 int32 解释，导致响度测量下溢与渲染字节错位。
static class AudioFormats
{
    public static bool IsIeeeFloat(WaveFormat fmt) =>
        fmt.Encoding == WaveFormatEncoding.IeeeFloat ||
        (fmt is WaveFormatExtensible ext &&
         ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));
}
