# AGC 文档索引

本目录保存 AGC 的设计与实施记录。

> **目录约定**：`superpowers/specs/` 与 `superpowers/plans/` 是 superpowers 插件的固定路径
> （`brainstorming` / `writing-plans` 等技能按此路径读写）。**请勿改名或搬迁**这两个子目录，
> 否则后续流程找不到既有文档；要新增文档请遵循同样的命名规则。

## 想了解什么，读哪篇

| 我想知道 | 读这篇 |
|---|---|
| 要解决什么问题、算法规格（BS.1770-4 测量、三层增益、限幅） | [`superpowers/specs/2026-09-03-agc-design.md`](superpowers/specs/2026-09-03-agc-design.md) |
| 系统音量如何映射为输出增益、为何与 AGC 目标解耦 | [`superpowers/specs/2026-12-23-agc-user-volume-decoupling-design.md`](superpowers/specs/2026-12-23-agc-user-volume-decoupling-design.md) |
| 极轻内容为什么能持续提升、增益上限怎么处理（含安全下行与分段基线校正） | [`superpowers/specs/2026-12-23-agc-unbounded-boost-design.md`](superpowers/specs/2026-12-23-agc-unbounded-boost-design.md) |
| 每块代码的职责、公共接口契约、逐任务实施步骤 | [`superpowers/plans/2026-09-03-agc-implementation.md`](superpowers/plans/2026-09-03-agc-implementation.md) |
| 开机自启弹黑窗口的根因与修法（WinExe + PE Subsystem 回归测试） | [`superpowers/specs/2026-09-10-agc-silent-startup-design.md`](superpowers/specs/2026-09-10-agc-silent-startup-design.md) |
| 静默自启的 TDD 步骤与真机验证清单 | [`superpowers/plans/2026-09-10-agc-silent-startup.md`](superpowers/plans/2026-09-10-agc-silent-startup.md) |
| 安装、使用、常见问题 | 仓库根 [`README.md`](../README.md) |
| 当前源码结构 | 本文档「当前代码结构」一节 |

## 文档清单

| 文件 | 类型 | 日期 | 状态 | 说明 |
|---|---|---|---|---|
| `specs/2026-09-03-agc-design.md` | 设计 | 2026-09-03 | 已实施 | 系统设计基线：数据流、组件、算法规格、UX、测试策略、关键取舍 |
| `plans/2026-09-03-agc-implementation.md` | 计划 | 2026-09-03 | 已执行 | 13 个任务的整体实施计划，含全局约束、接口契约与执行修正记录 |
| `specs/2026-09-10-agc-silent-startup-design.md` | 设计 | 2026-09-10 | 已实施 | 自启黑窗口根因分析与方案对比 |
| `plans/2026-09-10-agc-silent-startup.md` | 计划 | 2026-09-10 | 已执行 | 7 个任务的 TDD 实施计划 |
| `specs/2026-12-23-agc-user-volume-decoupling-design.md` | 设计 | 2026-12-23 | 已实施 | 系统音量与 AGC 目标解耦：独立输出增益 |
| `plans/2026-12-23-agc-user-volume-decoupling.md` | 计划 | 2026-12-23 | 已执行 | TDD 实施步骤 |
| `specs/2026-12-23-agc-unbounded-boost-design.md` | 设计 | 2026-12-23 | 已实施 | 取消 AGC 正向提升上限（含安全下行、源电平静音门限、分段基线校正） |
| `plans/2026-12-23-agc-unbounded-boost.md` | 计划 | 2026-12-23 | 已执行 | TDD 实施步骤 |

命名规则：设计文档 `YYYY-MM-DD-<主题>-design.md`，实施计划 `YYYY-MM-DD-<主题>.md`。

## 埋在大文档里的历史记录

`2026-09-03-agc-implementation.md` 有 2900 余行，以下内容在文末，容易漏读：

| 章节 | 内容 |
|---|---|
| `## 自审记录（计划 vs spec 覆盖）` | 计划与 spec 的覆盖度自审 |
| `## 执行修正记录（2026-09-03 workflow 执行后）` | 执行后回填的真实偏差：A 测试断言修正（7 处）、B 计划代码块编译缺陷、C 执行结果汇总、D 真机冒烟修正 |
| 计划中内嵌的 `# AGC — Auto Gain Control` | 根 `README.md` 的副本；**以根 README 为准**，此处仅保留计划原文 |

## 当前代码结构

```
AGC.sln
src/Agc/
  Agc.csproj            net8.0-windows, WinExe（GUI 子系统，见静默自启设计）, NAudio 2.2.1
  Program.cs            入口：单实例 Mutex、装配依赖、首启流程、100ms 控制节拍
  App/                  UI 层（Agc.App）
    TrayApp.cs            托盘图标、菜单、气泡提示、首启向导、诊断日志
    SettingsWindow.cs     WinForms 设置窗口
  Audio/                音频运行时（Agc.Audio）
    AudioEngine.cs        WASAPI 采集 → Pipeline → 渲染；设备变化重启、2s 心跳自愈
    CaptureFormatConverter.cs  采集字节 → float32 双声道 48k
    FrameRing.cs          单写单读环形缓冲（帧级）
    RingToMixProvider.cs  环 → 设备 MixFormat（IWaveProvider）
    AudioFormats.cs       Extensible/IEEE-float 格式判定
    DeviceManager.cs      端点枚举、CABLE 名称分类、默认设备切换、设备变化通知
    PolicyConfigClient.cs IPolicyConfig COM 互操作（设默认播放设备）
    SystemVolumeBinding.cs 系统音量 → 输出增益映射与静音（COM 生命周期见类注释）
  Config/               配置（Agc.Config）
    AgcConfig.cs          DTO
    ConfigStore.cs        JSON 读写、范围钳制、损坏备份
  Infrastructure/       基础设施（Agc.Infrastructure）
    FileLog.cs            IAgcLogger + 文本日志（1MB 轮转，保留 3 份）
    Autostart.cs          HKCU Run 自启项读写
  Dsp/                  纯 DSP（Agc.Dsp，不依赖上层）
tests/Agc.Tests/        xUnit 测试（net8.0-windows）
```

依赖方向为无环 DAG：`Program → App → Audio → {Dsp, Infrastructure}`；
`Config`、`Infrastructure`、`Dsp` 不依赖任何上层。

> **注意**：`2026-09-03-agc-implementation.md` 的 `## File Structure` 一节描述的是计划当时
> `App/` 单层布局（UI、音频、配置、日志混放）。代码已按角色拆分，**以本节为准**。
