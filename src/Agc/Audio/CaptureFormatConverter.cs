using Agc.Dsp;
using NAudio.Wave;

namespace Agc.Audio;

/// 采集侧：任意 PCM 字节 → float32 双声道 48k → Pipeline.Process → 结果写入 FrameRing
sealed class CaptureFormatConverter
{
    private readonly Pipeline _pipeline;
    private readonly FrameRing _ring;
    private readonly int _bytesPerSample;
    private readonly bool _isFloat;
    private readonly int _channels;
    private float[] _outL = new float[8192];
    private float[] _outR = new float[8192];

    public CaptureFormatConverter(WaveFormat src, Pipeline pipeline, FrameRing ring)
    {
        _pipeline = pipeline;
        _ring = ring;
        _channels = src.Channels;
        _bytesPerSample = src.BitsPerSample / 8;
        _isFloat = AudioFormats.IsIeeeFloat(src);
    }

    public void OnBytes(byte[] buffer, int bytes)
    {
        if (bytes <= 0) return;
        int frames = bytes / (_bytesPerSample * _channels);
        if (frames <= 0) return;
        if (_outL.Length < frames)
        {
            _outL = new float[frames + 1024];
            _outR = new float[frames + 1024];
        }
        if (_channels >= 2)
        {
            for (int i = 0; i < frames; i++)
            {
                _outL[i] = ReadSample(buffer, i * 2);
                _outR[i] = ReadSample(buffer, i * 2 + 1);
            }
        }
        else
        {
            for (int i = 0; i < frames; i++)
            {
                float s = ReadSample(buffer, i);
                _outL[i] = s; _outR[i] = s;     // 单声道复制两路
            }
        }
        _pipeline.Process(new[] { _outL, _outR }, frames);
        _ring.Write(_outL, _outR, frames);      // 处理后（含增益）的结果入环
    }

    private float ReadSample(byte[] b, int frame)
    {
        int off = frame * _bytesPerSample;
        if (off + _bytesPerSample > b.Length) return 0;
        if (_isFloat) return BitConverter.ToSingle(b, off);
        if (_bytesPerSample == 2) return BitConverter.ToInt16(b, off) / 32768f;
        if (_bytesPerSample == 3)
        {
            int v = b[off] | (b[off + 1] << 8) | (b[off + 2] << 16);
            if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
            return v / 8388608f;      // 24bit
        }
        if (_bytesPerSample == 4) return BitConverter.ToInt32(b, off) / 2147483648f;
        return 0;
    }
}
