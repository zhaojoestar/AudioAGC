# AGC 开机静默自启实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 让 AGC 开机自启时不再弹出控制台黑窗口，同时在后台静默常驻、保留故障弹窗。

**Architecture:** 根因是 `Agc.csproj` 的 `<OutputType>Exe</OutputType>` 编译出 Console 子系统可执行文件。把输出类型改为 `WinExe`，exe 路径与文件名不变，注册表自启项无需改动。用一个读取 PE 头断言 Subsystem 的单元测试把这个属性钉死，防止回退。

**Tech Stack:** C# / .NET 8（net8.0-windows）、WinForms、xUnit 2.7、`dotnet build -c Release -r win-x64`

依据 spec：`docs/superpowers/specs/2026-09-10-agc-silent-startup-design.md`

---

## 文件结构

| 文件 | 动作 | 职责 |
|---|---|---|
| `tests/Agc.Tests/StartupSubsystemTests.cs` | 新建 | 断言构建产物 `Agc.exe` 的 PE Subsystem 为 2（GUI），锁死"不得回退成控制台 exe" |
| `src/Agc/Agc.csproj` | 修改第 2 行 | `Exe` → `WinExe` |

不改动其他任何文件。工作区中另有 10 个未提交源文件属于用户正在进行的增益控制器改动，本计划不得 `git add` 它们。

---

### Task 1: 建立基线（编译前回归检查）

**Files:**
- 无改动（只读验证）

- [ ] **Step 1: 跑全部单元测试**

Run:
```powershell
cd E:\Projects\AGC; dotnet test
```
Expected: `已通过! - 失败: 0，通过: 75，已跳过: 0，总计: 75`

- [ ] **Step 2: 若出现失败则停止并报告**

测试不绿就不得继续重建——重建会把用户未提交的改动发布成开机自启版本。把失败测试名与断言输出原样报告，等用户决定。

---

### Task 2: 先写失败测试（锁死 GUI 子系统）

**Files:**
- Create: `tests/Agc.Tests/StartupSubsystemTests.cs`

- [ ] **Step 1: 写测试**

创建 `tests/Agc.Tests/StartupSubsystemTests.cs`，内容完整如下：

```csharp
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
```

- [ ] **Step 2: 跑测试确认失败（红）**

Run:
```powershell
cd E:\Projects\AGC; dotnet test --filter "FullyQualifiedName~StartupSubsystemTests"
```
Expected: FAIL，断言信息包含 `PE Subsystem = 3（Console）`。当前 csproj 是 `Exe`，所以此时必须红；若这里就绿了，说明构建产物不对，先排查再继续。

---

### Task 3: 改为 GUI 子系统（绿）

**Files:**
- Modify: `src/Agc/Agc.csproj:2`

- [ ] **Step 1: 改输出类型**

把 `src/Agc/Agc.csproj` 第 2 行由：

```xml
    <OutputType>Exe</OutputType>
```

改为：

```xml
    <OutputType>WinExe</OutputType>
```

- [ ] **Step 2: 跑测试确认通过（绿）**

Run:
```powershell
cd E:\Projects\AGC; dotnet test --filter "FullyQualifiedName~StartupSubsystemTests"
```
Expected: PASS，1 个测试通过。

- [ ] **Step 3: 跑全量测试确认无回归**

Run:
```powershell
cd E:\Projects\AGC; dotnet test
```
Expected: `已通过! - 失败: 0，通过: 76，已跳过: 0，总计: 76`（75 + 新增 1）。

---

### Task 4: 重建自启指向的 Release 产物

**Files:**
- 重新生成：`src/Agc/bin/Release/net8.0-windows/win-x64/`（注册表自启项指向此处）

- [ ] **Step 1: 退出正在运行的旧实例**

Run:
```powershell
Stop-Process -Name Agc -Force -ErrorAction SilentlyContinue; Start-Sleep -Seconds 2; (Get-Process Agc -ErrorAction SilentlyContinue).Count
```
Expected: 输出为空/0（旧实例已退出，exe 文件锁释放）。若仍在运行则再等 2 秒重试。

- [ ] **Step 2: 按注册表自启项同一路径重建**

Run:
```powershell
cd E:\Projects\AGC; dotnet build src\Agc\Agc.csproj -c Release -r win-x64
```
Expected: `已成功生成` / `Build succeeded`，且输出 exe 位于 `src\Agc\bin\Release\net8.0-windows\win-x64\Agc.exe`。

- [ ] **Step 3: 验证新 exe 的 PE 子系统**

Run:
```powershell
$p='E:\Projects\AGC\src\Agc\bin\Release\net8.0-windows\win-x64\Agc.exe'
$b=[System.IO.File]::ReadAllBytes($p)
$pe=[BitConverter]::ToInt32($b,0x3C)
"Subsystem={0} (2=GUI, 3=Console)" -f [BitConverter]::ToUInt16($b,$pe+24+0x44)
```
Expected: `Subsystem=2 (2=GUI, 3=Console)`

- [ ] **Step 4: 确认自启项未被改动**

Run:
```powershell
(Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run').AGC
```
Expected: `"E:\Projects\AGC\src\Agc\bin\Release\net8.0-windows\win-x64\Agc.exe"`（与改动前完全一致）

---

### Task 5: 模拟开机自启，验证无黑窗口且功能正常

**Files:**
- 无改动（运行时验证）

- [ ] **Step 1: 以 Windows 登录自启的同等方式拉起新 exe**

`Start-Process` 默认给控制台程序新开窗口，因此这是对登录弹窗的忠实模拟。

Run:
```powershell
Start-Process -FilePath 'E:\Projects\AGC\src\Agc\bin\Release\net8.0-windows\win-x64\Agc.exe'
Start-Sleep -Seconds 4
Get-Process Agc | Select-Object Id,ProcessName,MainWindowTitle,StartTime | Format-Table -AutoSize
```
Expected: 进程存在；`MainWindowTitle` 为空（托盘应用无主窗体）。

- [ ] **Step 2: 断言该进程没有附着任何控制台窗口**

Run:
```powershell
$sig = @'
using System;
using System.Runtime.InteropServices;
public static class AgcConsoleProbe {
  [DllImport("kernel32.dll")] public static extern bool FreeConsole();
  [DllImport("kernel32.dll")] public static extern bool AttachConsole(uint dwProcessId);
  [DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow();
}
'@
Add-Type -TypeDefinition $sig
$target = (Get-Process Agc).Id
[AgcConsoleProbe]::FreeConsole() | Out-Null
$attached = [AgcConsoleProbe]::AttachConsole([uint32]$target)
$hwnd = [AgcConsoleProbe]::GetConsoleWindow()
"attached=$attached consoleWindowHandle=$hwnd"
```
Expected: `attached=False consoleWindowHandle=0` —— 即该进程没有控制台，登录时不会有黑窗口。
（对照组：本步骤在 Task 3 之前对旧 exe 跑会得到 `attached=True` 且句柄非 0。）

- [ ] **Step 3: 确认音频引擎已启动（日志）**

Run:
```powershell
Get-Content "$env:LOCALAPPDATA\AGC\logs\agc.log" -Tail 6
```
Expected: 出现本次启动时间的 `engine running: CABLE Output (VB-Audio Virtual Cable) → <物理设备> (48000 Hz)`，以及随后的 `volume binding: ...` 行。

- [ ] **Step 4: 确认托盘图标在**

Run:
```powershell
Get-Process Agc | Select-Object -ExpandProperty Id; (Get-Item "$env:LOCALAPPDATA\AGC\config.json").LastWriteTime
```
Expected: 进程存活。人工确认：任务栏通知区有 AGC 图标（右键菜单可"启动/暂停自动音量""设置…""退出"）。若图标被折叠，展开通知区查看。

---

### Task 6: 提交改动

**Files:**
- Modify: `src/Agc/Agc.csproj`
- Create: `tests/Agc.Tests/StartupSubsystemTests.cs`

- [ ] **Step 1: 只暂存本任务的两个文件**

Run:
```powershell
cd E:\Projects\AGC
git add src/Agc/Agc.csproj tests/Agc.Tests/StartupSubsystemTests.cs
git status --short
```
Expected: 只有 `M  src/Agc/Agc.csproj` 与 `A  tests/Agc.Tests/StartupSubsystemTests.cs` 是已暂存；用户那 10 个文件保持未暂存状态 ` M`。

- [ ] **Step 2: 提交**

Run:
```powershell
cd E:\Projects\AGC
git commit -m "fix: build AGC as WinExe so logon autostart shows no console window"
git log --oneline -1
```
Expected: 新提交产生，工作区中用户的 10 个文件仍未提交（未被卷入）。

---

### Task 7: 真实开机验证

**Files:**
- 无改动

- [ ] **Step 1: 确认重启时机**

重启会中断当前 DSH 会话，因此**必须先问用户何时可以重启**，不得自行发起 `Restart-Computer`。

- [ ] **Step 2: 用户重启并登录后，读日志确认本次开机自启成功**

Run:
```powershell
Get-Content "$env:LOCALAPPDATA\AGC\logs\agc.log" -Tail 10
Get-Process Agc | Select-Object Id,StartTime,MainWindowTitle | Format-Table -AutoSize
```
Expected: 日志首行时间等于本次登录时间，含 `engine running: ...`；进程 StartTime 接近登录时间。

- [ ] **Step 3: 目视确认无黑窗口**

登录后观察 5 秒：桌面不出现黑色命令行窗口，通知区出现 AGC 托盘图标。若仍出现黑窗口，回到 Task 4 Step 3 检查实际被拉起的 exe 路径（可能有第二份 AGC 自启项或快捷方式）。
