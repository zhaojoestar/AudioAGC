using Agc.App;
using Xunit;

namespace Agc.Tests;

public class DeviceNameTests
{
    [Theory]
    [InlineData("CABLE Output (VB-Audio Virtual Cable)", true)]
    [InlineData("CABLE Input (VB-Audio Virtual Cable)", false)]   // 输入端点不算
    [InlineData("Speakers (Realtek(R) Audio)", false)]
    [InlineData("CABLE Output (VB-Audio Virtual Cable) 2", true)] // 多轨情况仍匹配
    [InlineData("", false)]
    public void DetectsCableOutput(string name, bool expected)
    {
        Assert.Equal(expected, DeviceManager.IsCableOutputName(name));
    }
}
