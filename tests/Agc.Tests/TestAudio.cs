namespace Agc.Tests;

public static class TestAudio
{
    /// 生成 sine，幅度 amps，长度 seconds 秒
    public static float[] Sine(double freq, int sampleRate, double amps, double seconds)
    {
        int n = (int)(sampleRate * seconds);
        var buf = new float[n];
        for (int i = 0; i < n; i++)
            buf[i] = (float)(amps * Math.Sin(2 * Math.PI * freq * i / sampleRate));
        return buf;
    }

    public static double RmsDb(float[] buffer, int start = 0, int? count = null)
    {
        int n = count ?? buffer.Length - start;
        double sum = 0;
        for (int i = start; i < start + n; i++) sum += buffer[i] * (double)buffer[i];
        return 10 * Math.Log10(sum / n + 1e-300);
    }

    /// 把单通道喂进 KWeighting，返回输出/输入 RMS 比（dB），取后一半样本（稳态）
    public static double ResponseDb(float[] input, int sampleRate, Action<float[]> process)
    {
        var outBuf = (float[])input.Clone();
        process(outBuf);
        int start = outBuf.Length / 2;
        return RmsDb(outBuf, start) - RmsDb(input, start);
    }
}
