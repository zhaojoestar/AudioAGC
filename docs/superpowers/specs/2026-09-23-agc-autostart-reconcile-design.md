# AGC 自启项启动自愈设计文档

- 日期：2026-09-23
- 状态：已批准（2026-09-23）
- 范围：让 `HKCU\...\Run` 中的 AGC 自启项在每次启动时自动纠正到当前 exe；顺带修掉测试中写死 TFM 路径的同类根因
- 前提：不改 `config.json` 结构、不迁移安装位置、不改历史文档

## 1. 问题与根因

### 1.1 现象

`Agc.csproj` 的 TFM 从 `net8.0-windows` 改为 `net8.0-windows10.0.19041.0` 后，构建输出目录随之变为
`bin\Release\net8.0-windows10.0.19041.0\`，但注册表自启项仍指向旧目录：

```
before: "E:\Projects\AGC\src\Agc\bin\Release\net8.0-windows\win-x64\Agc.exe"       (2026-09-10 构建)
after : "E:\Projects\AGC\src\Agc\bin\Release\net8.0-windows10.0.19041.0\Agc.exe"  (2026-09-23 构建，人工修正)
```

后果：下次登录拉起的是 9/10 的旧二进制——没有 SMTC 分段信号源、没有分段调音。人工修正一次只解决当下，**下次 TFM 或输出目录再变仍会复发**。

### 1.2 根因（证据）

| 检查项 | 证据 | 结论 |
|---|---|---|
| 自启项写入点 | `TrayApp.cs:118`（首启向导）、`SettingsWindow.cs:230`（设置保存） | 仅"用户主动操作"时才写；启动路径不校验 |
| 写入内容 | `Autostart.cs:13` 写入 `Environment.ProcessPath` | 值随 exe 所在目录而定 |
| TFM 已变更 | `Agc.csproj:6` 为 `net8.0-windows10.0.19041.0`；旧目录产物仍在 | 路径失配，且旧产物掩盖了问题 |
| 同类根因 | `StartupSubsystemTests.cs:44` 写死 `bin\Debug\net8.0-windows\Agc.exe` | 该测试目前**依靠 9/22 的旧产物**才通过；`dotnet clean` 后必然失败 |
| 其他自启来源 | 启动文件夹仅有 `desktop.ini`；计划任务无 AGC 项 | Run 项是唯一来源，只需保证这一处正确 |

## 2. 目标与非目标

### 2.1 目标

1. AGC 启动时，若自启已启用而注册表项与当前 exe 不一致，自动改写为当前 exe 全路径。
2. 修正动作对用户可见（写日志），便于事后确认"到底修没修"。
3. 注册表读写失败（无权限等）不得阻止 AGC 启动。
4. 停用自启（`config.Autostart == false`）时**绝不**触碰注册表——不删除用户可能手工添加的项。

### 2.2 非目标（YAGNI）

- 不迁移到 `%LOCALAPPDATA%\AGC\AGC.exe` 固定安装位置（属另一形态的改动，见 §3 方案 C）。
- 不新增 `config.json` 字段，不改动 `Autostart` 的键名 `AGC` 与值格式（带引号全路径）。
- 不支持"多个副本各自自启"，不做 exe 路径规范化（8.3 短名、`..`、符号链接）。
- 不引入计划任务 / 启动文件夹 / 服务等第二种自启机制。
- 不改历史文档（`2026-09-10` 的 spec/plan 是当时的真实记录）。

## 3. 方案对比

| 方案 | 做法 | 取舍 | 结论 |
|---|---|---|---|
| **A. 启动时自愈** | 启动时比对注册表值与 `Environment.ProcessPath`，不一致则改写 | 改动小、集中在 `Autostart`；每次启动自动纠正，无需用户干预；依赖"启动"这一时机 | **采用** |
| B. 维持现状 | 只在首启向导 / 设置保存时写 | 已证明会陈旧（本次即由人工补救）；同一个坑会重复踩 | 否决 |
| C. 迁到固定安装位置 | 自启指向 `%LOCALAPPDATA%\AGC\AGC.exe` | 更接近正式安装形态；但需引入发布/安装步骤与更新策略，超出"修自启项"范围 | 本轮否决，另议 |
| D. 改用计划任务 / 启动文件夹 | 换一种自启机制 | 与现有 Run 项并存会造成双重来源；需要额外清理与权限处理 | 否决 |

方案 A 与 B 并不互斥：首启向导与设置保存继续按现状写（那里本来就写对），A 只是补上"启动时校验"这一步。

## 4. 设计

### 4.1 接口

注册表 I/O 抽到接口，决策逻辑保持纯粹，便于用内存假存储测试：

```csharp
public interface IAutostartStore          // 生产实现：RegistryAutostartStore（当前 Run 键读写）
{
    string? Read();
    void Write(string value);
    void Delete();
}

public enum AutostartReconcileResult { SkippedDisabled, Unchanged, Repointed, Failed }

public static class Autostart
{
    public static void Apply(bool enabled);                                   // 现状语义，保留
    public static AutostartReconcileResult Reconcile(                         // 新增：启动自愈
        bool enabled, string? currentExePath, IAutostartStore store);
}
```

`Reconcile` 不依赖 logger：它返回结果，由调用方决定怎么记日志。这样单元测试无需构造日志器，`Agc.Infrastructure` 也不必新增依赖。

### 4.2 决策规则

| 条件 | 结果 | 注册表动作 |
|---|---|---|
| `enabled == false` | `SkippedDisabled` | 无（不删除） |
| 值为 `null` / 仅空白 | `Repointed` | 写入当前路径 |
| 去引号去空白后与当前路径相等（`OrdinalIgnoreCase`） | `Unchanged` | 无 |
| 与当前路径不同 | `Repointed` | 写入当前路径 |
| `currentExePath` 为 `null` / 仅空白 | `Failed` | 无（宁可不改，也不写入空路径） |
| 读取或写入抛异常 | `Failed` | 无（异常被吞掉） |

写入格式与现状一致：`"<全路径>"`（含引号），值类型 `REG_SZ`。路径比较**只做**去引号、去首尾空白、忽略大小写——不做完整规范化。

### 4.3 调用点

`Program.cs` 在 logger 构造完成之后、进入首启分支之前调用一次：

```csharp
var reconcile = Autostart.Reconcile(config.Autostart, Environment.ProcessPath, new RegistryAutostartStore());
if (reconcile == AutostartReconcileResult.Repointed)
    logger.Info($"autostart: repointed to \"{Environment.ProcessPath}\"");
else if (reconcile == AutostartReconcileResult.Failed)
    logger.Warning("autostart: repoint failed (registry write error)");
```

`RunFirstRunGuide`（`TrayApp.cs:118`）与设置保存（`SettingsWindow.cs:230`）不变：首启时 `config.Autostart` 默认为 `false`，`Reconcile` 返回 `SkippedDisabled` 后由向导按用户选择写入正确路径。

### 4.4 附带修复：测试中写死 TFM 路径
`StartupSubsystemTests.LocateDebugBuildOutput` 改为使用测试输出目录中的 `Agc.exe`：

```csharp
return Path.Combine(AppContext.BaseDirectory, "Agc.exe");
```

理由：测试项目已 `ProjectReference` 主工程，构建时会把 `Agc.exe` 复制到测试输出目录；该副本与主输出同源（实测 PE Subsystem = 2，且为当前构建），既保持"验证构建产物子系统"的意图，又不再写死 TFM、不再依赖旧产物。原"向上找 `AGC.sln`"的兜底逻辑随之删除。

### 4.5 局限：自愈的触发时机

自愈逻辑在当前 exe 内部，**只有当前 exe 被拉起时才会执行**。若注册表项指向的旧 exe 仍在磁盘上，登录时 Windows 拉起的是旧 exe——它不含自愈逻辑，于是条目不会被纠正；必须等新版被手动启动一次（或旧目录被清理后自启失败引起注意），条目才会被修好。

因此本方案的准确表述是：**一旦新二进制运行过，条目就被纠正并保持正确**（含此后每次变更后的首次手动启动）。它无法在"旧二进制仍可被拉起"的局面下自愈，那个窗口只有把自启指向稳定安装位置（§3 方案 C，本轮未做）才能彻底消除。

## 5. 验证方法

| 验证项 | 方法 | 通过标准 |
|---|---|---|
| 决策规则 | 新增 `AutostartReconcileTests`（内存假存储，10 例：禁用 / 值缺失、空串、纯空白 / 仅大小写差异 / 仅引号与空白差异 / 路径不同 / 写入抛异常 / 读取抛异常 / 当前路径为空白） | 全部通过 |
| 无回归 | `dotnet test AGC.sln`（基线：118 通过） | 全部通过 |
| 测试不再依赖旧产物 | 删除 `bin\Debug\net8.0-windows\` 后重跑 `StartupSubsystemTests` | 仍通过 |
| 真机自愈生效 | 故意把注册表写成旧路径 → **手动**启动新版 AGC（即 §4.5 可覆盖的场景）→ 读 `agc.log` 与注册表 | 日志出现 `autostart: repointed …`，注册表为当前路径 |
| 幂等 | 再次启动 AGC | 无 `repointed` 行（`Unchanged`） |
| 引擎不受影响 | 读 `agc.log` 尾部 | 出现 `engine running: CABLE Output … → …` |

## 6. 风险与回滚

- **风险**：用户若有意把自启指向另一个 AGC 副本，自愈会覆盖它。缓解：仅在 `Autostart == true` 时动作，且每次改写都留日志；真要支持多副本时再加显式开关。
- **风险**：注册表写入被安全软件拦截。缓解：返回 `Failed` 并记 warning，不影响 AGC 启动与音频处理。
- **风险**：路径比较规则过简（不做 8.3 短名 / 大小写以外的规范化），可能把"同一个文件的另一种写法"判为不同而多写一次。影响仅为一次多余写入，可接受。
- **回滚**：删除 `Program.cs` 中的 `Reconcile` 调用（一行）即可回到现状；`Apply` 的既有行为未改动，注册表无残留副作用。
