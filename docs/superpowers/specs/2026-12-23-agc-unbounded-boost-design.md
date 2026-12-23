# AGC 取消正向提升上限设计

- 日期：2026-12-23
- 状态：已批准（2026-12-23，方向与详细设计确认）
- 前置文档：[2026-09-03 AGC 设计](2026-09-03-agc-design.md)、[2026-12-23 用户音量解耦设计](2026-12-23-agc-user-volume-decoupling-design.md)

## 1. 背景与目标

### 1.1 问题

用户音量解耦后，系统音量已成为独立输出增益，但 AGC 内容归一仍把正向增益钳在 `+15 dB`。因此极轻内容（默认目标 -16 LUFS 时需要超过 +15 dB 提升）仍无法归一到目标，只能停在 +15 dB 上限处。

用户要求：极轻内容放宽归一上限，归一无上限。

### 1.2 范围决策（2026-12-23 确认）

1. 只取消**正向提升上限**（`+15 dB`）；
2. 保留 `-15 dB` 压制上限（响内容仍最多压 15 dB）；
3. 保留 `-70 LUFS` 静音门限（低于该门限的内容仍按静音处理，不提升）；
4. 删除基于 `+15 dB` 上限的“内容过轻 / 主音量过低”提示（气泡、设置复选框、`LowVolumeNotify` 配置、状态提示、`AtPositiveClamp` 链路）。

### 1.3 非目标

- 不改用户输出增益映射（0% 静音、50% = 0 dB、100% = +8 dB）；
- 不改预热 30 秒、三层控制速率、分段调音与静音门限；
- 不改峰值限幅器与响度测量算法；
- 不改变响内容的 -15 dB 压制上限。

## 2. 行为规格

### 2.1 正向无人工上限

`GainController` 不再对目标增益施加正向 clamp。对高于静音门限的内容，增益可以持续提升，直到测量输出达到 `TargetLufs`（默认 -16 LUFS）。

- 实际最大提升由静音门限决定：内容刚高于 -70 LUFS 时，目标 -16 LUFS 约需 +54 dB；目标 -8 LUFS 时约需 +62 dB。不存在人为的 +15 dB 上限。
- 保留 `MinGainDb = -15`：目标增益仍不低于 -15 dB。
- 静音门限逻辑不变：`MomentaryLufs < -70` 视为静音，保持当前增益、不提升；持续 10 秒时标记集成窗口重置。
- 预热期仍用短时基准并限制单 tick 误差（`PreheatClampDb = 6`），但该限制不是最终增益上限；增益按现有速率逐步上升。
- 达到目标的响应时间沿用现有预热与速率限制，不保证瞬间到位。

### 2.2 删除上限提示

`+15 dB` 上限不存在后，以下内容全部移除：

- `GainControllerOptions.MaxGainDb`、`ClampNotifySec`；
- `GainController.AtPositiveClamp`、`_clampSeconds`；
- `PipelineStats.AtPositiveClamp`（含 Pipeline 快照）；
- 托盘气泡及 `_lowVolumeNotified` 状态；
- 设置窗口“内容过轻提示（AGC 增益上限）”复选框与状态栏上限提示；
- `AgcConfig.LowVolumeNotify` 配置项。

旧配置文件中的 `LowVolumeNotify` 字段会被 JSON 反序列化忽略，不影响加载。

## 3. 组件改动

| 文件 | 改动 |
|---|---|
| `src/Agc/Dsp/GainController.cs` | 删除 `MaxGainDb`/`ClampNotifySec`/`AtPositiveClamp`/`_clampSeconds`；两处目标计算由 `Math.Clamp(..., MinGainDb, MaxGainDb)` 改为只施加 `MinGainDb` 下限；更新相关注释 |
| `src/Agc/Dsp/Pipeline.cs` | 删除 `PipelineStats.AtPositiveClamp`、`_snapClamp` 与快照读写 |
| `src/Agc/App/TrayApp.cs` | 删除低音量气泡分支与 `_lowVolumeNotified` 字段 |
| `src/Agc/App/SettingsWindow.cs` | 删除上限提示复选框、`_lowNotifyCheck`、状态栏 `clampHint` 与保存赋值 |
| `src/Agc/Config/AgcConfig.cs` | 删除 `LowVolumeNotify` |
| `src/Agc/Dsp/SegmentGate.cs` | 删除对已不存在的 `GainController.AtPositiveClamp` 的注释引用 |
| 注释/文档 | 更新 `GainController`、`SystemVolumeBinding`、`UserVolumeCurve` 中“±15 dB”相关说明；README、09-03 基线、12-23 用户音量设计、09-22 分段设计补注；新增本设计文档与索引 |

## 4. 边界与代价

- 极轻内容被大幅提升时，底噪会被一起放大；峰值限幅器只防爆音，不降底噪。这是取消正向上限的必然代价。
- 静音门限仍保护数字静音与近静音（低于 -70 LUFS），不会无限放大无声段。
- 分段冻结期间仍按现有逻辑保持增益；正向无上限不改变“段内冻结”的语义。
- 用户输出增益、静音（0%/端点静音）与峰值限幅顺序不变。

## 5. 测试与验证

### 5.1 单元测试

- 删除 `PositiveClamp_SaturatesFlagsAfterFiveMinutes`。
- 新增：极轻内容（例如 -60 LUFS，高于 -70 门限）在常规层可产生超过 +15 dB 的目标（验证无可达上限）。
- 新增：极响内容仍被压到 -15 dB 下限（验证负向上限保留）。
- 既有静音段测试保持通过（验证 -70 LUFS 门限未变）。
- 其余 GainController/Pipeline 测试保持通过。

### 5.2 真机验证

1. 播放极轻内容（需要超过 +15 dB 提升），确认最终响度能继续趋近目标，而不是停在旧上限；
2. 播放响内容，确认仍最多压 15 dB；
3. 播放静音/近静音段，确认不会被大幅提升（静音门限仍生效）；
4. 检查托盘/设置：原“内容过轻提示”复选框和气泡已移除，设置可正常保存；
5. 旧配置（含 `LowVolumeNotify`）可正常加载，不报错。

## 6. 关键取舍

| 决策 | 理由 |
|---|---|
| 只取消正向上限，保留 -15 dB 压制上限 | 用户明确要求解决极轻内容；响内容压制行为保持不变，减少行为回退面 |
| 保留 -70 LUFS 静音门限 | 防止对数字静音/近静音无限放大底噪；同时给出实际最大提升的自然边界 |
| 不保留“上限提示” | 上限已不存在，提示失去语义；继续显示会误导 |
| 不改预热与速率 | 本次只解决“上限”问题；响应速度是另一项独立取舍 |
| 不新增高增益警告 | 未要求；如需可在后续单独设计“底噪放大提醒” |
