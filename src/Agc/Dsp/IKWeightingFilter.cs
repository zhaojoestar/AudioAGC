namespace Agc.Dsp;

public interface IKWeightingFilter
{
    void Process(float[][] channels, int frameCount);
    void Reset();
}
