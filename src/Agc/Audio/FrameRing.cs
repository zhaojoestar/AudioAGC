namespace Agc.Audio;

/// 单写单读环形缓冲（帧级，float 立体声）。写入超容时丢最旧帧（音频实时性优先）。
sealed class FrameRing
{
    private readonly float[] _l, _r;
    private readonly int _cap;
    private int _writePos;
    private int _readPos;

    public FrameRing(int capacityFrames)
    {
        _cap = Math.Max(2, capacityFrames);   // 至少留一格，区分空/满
        _l = new float[_cap];
        _r = new float[_cap];
    }

    public void Write(float[] left, float[] right, int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            if (IsFull)
                _readPos = (_readPos + 1) % _cap;   // 满：丢最旧一帧
            _l[_writePos] = left[i];
            _r[_writePos] = right[i];
            _writePos = (_writePos + 1) % _cap;
        }
    }

    /// 有数据且未满
    public bool CanRead => _writePos != _readPos;

    /// 环形缓冲满 = 写指针追上读指针前一位
    private bool IsFull => (_writePos + 1) % _cap == _readPos;

    public bool Read(out float l, out float r)
    {
        if (!CanRead) { l = 0; r = 0; return false; }
        l = _l[_readPos]; r = _r[_readPos];
        _readPos = (_readPos + 1) % _cap;
        return true;
    }
}
