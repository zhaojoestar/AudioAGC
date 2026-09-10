using Agc.Audio;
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

    [Theory]
    [InlineData("CABLE Input (VB-Audio Virtual Cable)", true)]
    [InlineData("CABLE Output (VB-Audio Virtual Cable)", false)]       // 采集端点不是默认播放目标
    [InlineData("CABLE In 16ch (VB-Audio Virtual Cable)", false)]      // 16ch 无采集侧，不可作路由体
    [InlineData("扬声器 (Realtek(R) Audio)", false)]
    [InlineData("", false)]
    public void DetectsCableRenderInput(string name, bool expected)
    {
        Assert.Equal(expected, DeviceManager.IsCableRenderInputName(name));
    }

    [Theory]
    [InlineData("CABLE Input (VB-Audio Virtual Cable)", "id", true)]
    [InlineData("CABLE In 16ch (VB-Audio Virtual Cable)", "id", true)]   // 任何 CABLE 端点都不得回环路由
    [InlineData("扬声器 (Realtek(R) Audio)", "id", false)]
    [InlineData("扬声器 (Realtek(R) Audio)", "vb-audio-something", true)] // ID 含 vb-audio 同样拒收
    public void DetectsCableRenderForRouting(string name, string id, bool expected)
    {
        Assert.Equal(expected, DeviceManager.IsCableRenderDeviceName(name, id));
    }
}
