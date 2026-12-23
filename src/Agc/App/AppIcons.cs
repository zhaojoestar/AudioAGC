using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace Agc.App;

/// <summary>加载内嵌的 AGC 图标资源；按用途挑选合适的尺寸。</summary>
internal static class AppIcons
{
    private const string ActiveResource = "Agc.Assets.tray-active.ico";
    private const string PausedResource = "Agc.Assets.tray-paused.ico";

    /// <summary>托盘图标：绿色=自动运行，灰色=暂停（旁路）。</summary>
    public static Icon LoadTray(bool paused) =>
        Load(paused ? PausedResource : ActiveResource, SystemInformation.SmallIconSize);

    /// <summary>设置窗口标题栏图标，使用活动态的较大尺寸。</summary>
    public static Icon LoadWindow() =>
        Load(ActiveResource, SystemInformation.IconSize);

    private static Icon Load(string resourceName, Size size)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"缺少内嵌图标资源：{resourceName}");
        // Icon 在构造时已把数据读入，关闭流不影响后续使用。
        return new Icon(stream, size);
    }
}
