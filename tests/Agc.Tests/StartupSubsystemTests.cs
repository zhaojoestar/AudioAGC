using System.IO;
using Xunit;

namespace Agc.Tests;

/// <summary>
/// 回归防护：Agc.exe 必须是 GUI 子系统（PE Subsystem = 2）。
/// 若退回 Console 子系统（3），开机自启时 Windows 会分配控制台窗口 —— 用户看到的"弹窗"。
/// </summary>
public sealed class StartupSubsystemTests
{
    private const ushort ImageSubsystemWindowsGui = 2;
    private const ushort ImageSubsystemWindowsCui = 3;

    [Fact]
    public void BuildOutput_IsGuiSubsystem_SoLogonAutostartShowsNoConsoleWindow()
    {
        string exe = LocateDebugBuildOutput();
        Assert.True(File.Exists(exe),
            $"未找到构建产物：{exe}（dotnet test 会先构建 Agc.csproj，该文件应存在）");

        ushort subsystem = ReadPeSubsystem(File.ReadAllBytes(exe));

        Assert.True(subsystem == ImageSubsystemWindowsGui,
            $"{exe} 的 PE Subsystem = {subsystem}（{Describe(subsystem)}），期望 {ImageSubsystemWindowsGui}（GUI）。" +
            "Console 子系统会在登录自启时弹出黑窗口。");
    }

    private static string Describe(ushort subsystem) => subsystem switch
    {
        ImageSubsystemWindowsGui => "GUI/WinExe",
        ImageSubsystemWindowsCui => "Console",
        _ => "未知"
    };

    /// <summary>从测试输出目录向上找到含 AGC.sln 的仓库根，再定位 Debug 构建的 Agc.exe。</summary>
    private static string LocateDebugBuildOutput()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AGC.sln")))
            dir = dir.Parent;

        Assert.True(dir != null, "未能从 " + AppContext.BaseDirectory + " 向上找到 AGC.sln");
        return Path.Combine(dir!.FullName, "src", "Agc", "bin", "Debug", "net8.0-windows", "Agc.exe");
    }

    /// <summary>读 PE32+ 可选头 0x44 偏移处的 Subsystem 字段（PE 头以 e_lfanew 指向 PE 签名）。</summary>
    private static ushort ReadPeSubsystem(byte[] pe)
    {
        int peHeaderOffset = BitConverter.ToInt32(pe, 0x3C);
        Assert.Equal(0x00004550u, BitConverter.ToUInt32(pe, peHeaderOffset)); // "PE\0\0"

        int optionalHeaderOffset = peHeaderOffset + 24;                       // 4 字节签名 + 20 字节 COFF 头
        Assert.Equal(0x20B, BitConverter.ToUInt16(pe, optionalHeaderOffset)); // PE32+ 魔数

        return BitConverter.ToUInt16(pe, optionalHeaderOffset + 0x44);
    }
}
