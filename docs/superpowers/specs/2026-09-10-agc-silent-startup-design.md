# AGC 开机静默自启设计文档

- 日期：2026-09-10
- 状态：已批准（2026-09-10）
- 范围：消除开机自启时弹出的窗口，使 AGC 在后台静默常驻
- 前提：不改变 AGC 的音频处理逻辑，不触碰工作区中正在修改的 10 个源文件

## 1. 问题与根因

### 1.1 现象

每次开机（登录）后，AGC 自动启动并弹出一个窗口，用户要求改为静默后台、不弹窗。

### 1.2 根因（已用证据确认）

| 检查项 | 证据 | 结论 |
|---|---|---|
| 自启机制 | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下存在 `AGC = "E:\Projects\AGC\src\Agc\bin\Release\net8.0-windows\win-x64\Agc.exe"` | 注册表 Run 项拉起，无参数 |
| 启动的 exe 子系统 | 读取 PE 头：`Subsystem = 3`（IMAGE_SUBSYSTEM_WINDOWS_CUI） | **控制台子系统程序**；Windows 拉起时必然分配控制台窗口，程序常驻故窗口常挂 |
| 进程主窗口 | 运行中的 `Agc`（PID 21120）`MainWindowTitle` 为空 | 程序本身无主窗体，是纯托盘应用 |
| 首启向导 | `config.json` 中 `FirstRunCompleted: true` | 不会走 `RunFirstRunGuide` 的 MessageBox |
| 引擎启动失败弹窗 | `logs\agc.log` 含 `engine running: CABLE Output (VB-Audio Virtual Cable) → 扬声器 (Realtek(R) Audio) (48000 Hz)` | 引擎启动正常，不会走 `MessageBox.Show("无法启动音频引擎…")` |
| 源码是否依赖控制台 | 全 `src` 目录搜索 `Console.` 无匹配 | 改用 GUI 子系统不会丢失任何输出 |

**根因**：`src/Agc/Agc.csproj` 中 `<OutputType>Exe</OutputType>`。WinForms 项目应为 `WinExe`；`Exe` 生成控制台子系统可执行文件，因此自启时出现黑窗口。

## 2. 目标与非目标

### 2.1 目标

1. 开机自启后不再出现任何黑窗口（控制台窗口）。
2. AGC 仍在后台正常运行：托盘图标可见、音频引擎正常采集与渲染。
3. 出现真实故障（如音频引擎无法启动）时，仍以弹窗告知用户，不静默失效。

### 2.2 非目标（YAGNI）

- 不改为 Windows 服务、不改为计划任务、不引入 VBS/批处理包装脚本。
- 不新增 `--silent` / `--autostart` 等启动参数，不区分"自启"与"手动启动"的弹窗策略。
- 不关闭托盘气泡通知，不改变托盘交互与设置窗口行为。
- 不改动自启注册表项的写入逻辑与键名。
- 不重构音频流水线，不修改当前工作区中未提交的 10 个源文件。

## 3. 方案对比

| 方案 | 做法 | 取舍 | 结论 |
|---|---|---|---|
| **A. 改输出类型** | `Agc.csproj` 中 `Exe` → `WinExe` | 一行源码改动；exe 路径不变，注册表自启项无需改动；无新增文件与运行机制 | **采用** |
| B. 包装脚本隐藏窗口 | 保留控制台 exe，用 VBS / 计划任务以隐藏方式拉起 | 多一个脚本文件、自启机制变复杂；用户手动双击 exe 时仍弹黑窗口；排障链路变长 | 否决 |
| C. 编译期覆盖属性 | 构建时传 `-p:OutputType=WinExe` | 源码不动，但下一次普通 `dotnet build` 会覆盖回控制台 exe，结果不稳定 | 否决 |

## 4. 设计

### 4.1 改动点

单点改动，`src/Agc/Agc.csproj`：

```xml
<OutputType>WinExe</OutputType>
```

其余文件均不修改。特别地：

- `Autostart.cs` 保持原样。它以 `Environment.ProcessPath` 写入 exe 全路径，本次改动不改变 exe 路径与文件名，故注册表中已有的自启项继续有效，无需重写。
- 诊断信息继续走 `FileLog`（`%LOCALAPPDATA%\AGC\logs\agc.log`）。WinExe 无标准输出，但源码中本就没有 `Console.` 调用，无行为损失。
- 引擎启动失败仍保留 `MessageBox.Show`（用户已确认：只去掉黑窗口，保留错误弹窗）。

### 4.2 编译与部署

1. 退出正在运行的 AGC 实例（否则 exe 被占用，重建失败）。
2. `dotnet build -c Release -r win-x64` 重建到原路径 `src\Agc\bin\Release\net8.0-windows\win-x64\`（与注册表自启项指向的路径一致）。
3. 副作用说明：重建会把工作区中已存在的 10 个未提交源文件改动一并编入，因此**编译前必须先跑 `dotnet test`**，确认这些改动未破坏单元测试。

### 4.3 验证方法

| 验证项 | 方法 | 通过标准 |
|---|---|---|
| 单元测试未回归 | `dotnet test` | 全部通过 |
| exe 为 GUI 子系统 | 读 PE 头 `OptionalHeader.Subsystem` | 值为 `2`（IMAGE_SUBSYSTEM_WINDOWS_GUI） |
| 模拟自启无黑窗口 | 以 Windows 拉起自启项的方式启动 exe，检查进程是否附着控制台窗口 | 无控制台窗口；托盘图标出现 |
| 引擎仍工作 | 读 `agc.log` 尾部 | 新增 `engine running: …` 行 |
| 自启项未被破坏 | 读 `HKCU\...\Run` 的 `AGC` 值 | 仍指向同一路径 |
| 真实开机验证 | 重启机器，登录后观察 | 无黑窗口，托盘图标在，日志有本次启动记录 |

### 4.4 风险与回滚

- **风险**：`WinExe` 后若将来有人加入 `Console.WriteLine` 诊断，输出将不可见。缓解：诊断一律走 `FileLog`，本设计已写明。
- **风险**：重建会把在改的增益控制器改动一并发布。缓解：编译前跑测试；若测试失败则先停下报告，不强行发布。
- **回滚**：把 `<OutputType>` 改回 `Exe` 并重建即可，无数据或注册表副作用。
