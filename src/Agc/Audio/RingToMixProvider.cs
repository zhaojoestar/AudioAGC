using NAudio.Wave;

namespace Agc.Audio;

/// 渲染侧：从 FrameRing 拉帧 → 设备 MixFormat（16bit / float 交错，1-2ch），空则补静音
sealed class RingToMixProvider : IWaveProvider
{
    private readonly FrameRing _ring;
    private readonly WaveFormat _format;
    private readonly bool _isFloatOut;
    private readonly bool _mono;
    private readonly byte[] _sampleBytes;

    public RingToMixProvider(FrameRing ring, WaveFormat mix)
    {
        _ring = ring;
        _format = mix;
        _isFloatOut = AudioFormats.IsIeeeFloat(mix);
        _mono = mix.Channels == 1;
        _sampleBytes = new byte[_isFloatOut ? 4 : 2];
    }

    public WaveFormat WaveFormat => _format;

    public int Read(byte[] buffer, int offset, int count)
    {
        int blockAlign = _format.BlockAlign;
        int frames = count / blockAlign;
        int written = 0;
        for (int i = 0; i < frames; i++)
        {
            float l, r;
            bool has = _ring.Read(out l, out r);
            if (!has) { l = 0; r = 0; }              // 欠载：补静音
            if (_isFloatOut)
            {
                WriteSample(buffer, offset + written, l); written += 4;
                if (!_mono) { WriteSample(buffer, offset + written, r); written += 4; }
            }
            else
            {
                short sl = ToInt16(l);
                Buffer.BlockCopy(new[] { (byte)(sl & 0xFF), (byte)(sl >> 8) }, 0, buffer, offset + written, 2);
                written += 2;
                if (!_mono)
                {
                    short sr = ToInt16(r);
                    Buffer.BlockCopy(new[] { (byte)(sr & 0xFF), (byte)(sr >> 8) }, 0, buffer, offset + written, 2);
                    written += 2;
                }
            }
        }
        return written;
    }

    private void WriteSample(byte[] buffer, int offset, float s)
    {
        byte[] b = BitConverter.GetBytes(s);
        Buffer.BlockCopy(b, 0, buffer, offset, 4);
    }

    private static short ToInt16(float s) => (short)(Math.Clamp(s, -1f, 1f) * 32767f);
}
