# 取消 AGC 正向提升上限实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 取消 AGC 内容归一的 +15 dB 正向提升上限，让极轻内容可以持续提升到目标；保留 -15 dB 压制上限与 -70 LUFS 静音门限，并移除已失效的上限提示。

**Architecture:** `GainController` 保留 `MinGainDb = -15` 的下限，只移除正向 clamp；`-70 LUFS` 静音门限继续限制近静音内容，实际最大提升由该门限决定。基于 +15 dB 上限的 `AtPositiveClamp`、提示气泡、设置复选框和 `LowVolumeNotify` 配置一并删除。用户音量仍为独立输出增益。

**Tech Stack:** C# / .NET 8（`net8.0-windows10.0.19041.0`）、xUnit、WinForms。

> 执行补充（2026-12-23）：Task 1 质量审查后用户确认加入设计 §7（安全下行、源电平静音门限、分段基线校正）；Task 2 还包含延迟的 AtPositiveClamp/ClampNotifySec 清理。实际实现以设计 §7 与提交记录为准。

---

## 文件结构

- 修改 `src/Agc/Dsp/GainController.cs`：移除正向上限相关选项/字段/属性，只保留负向 clamp。
- 修改 `tests/Agc.Tests/GainControllerTests.cs`：删除上限计时测试，新增轻内容超过 +15 dB、响内容仍 -15 dB、静音门限仍生效测试。
- 修改 `src/Agc/Dsp/Pipeline.cs`：删除 `AtPositiveClamp` 快照字段。
- 修改 `src/Agc/App/TrayApp.cs`、`src/Agc/App/SettingsWindow.cs`、`src/Agc/Config/AgcConfig.cs`：删除上限提示气泡、复选框、状态提示与配置项。
- 修改 `src/Agc/Dsp/SegmentGate.cs`、`src/Agc/Audio/SystemVolumeBinding.cs`、`src/Agc/Dsp/UserVolumeCurve.cs`：更新过期注释。
- 修改 `tests/Agc.Tests/ConfigStoreTests.cs`：旧配置含 `LowVolumeNotify` 仍可加载。
- 修改 `README.md`、`docs/README.md`、`docs/superpowers/specs/2026-09-03-agc-design.md`、`docs/superpowers/specs/2026-09-22-agc-segment-mode-design.md`、`docs/superpowers/specs/2026-12-23-agc-user-volume-decoupling-design.md`。

---

### Task 1: GainController 取消正向提升上限

**Files:**
- Modify: `src/Agc/Dsp/GainController.cs`
- Test: `tests/Agc.Tests/GainControllerTests.cs`

- [ ] **Step 1: 写失败测试**

在 `tests/Agc.Tests/GainControllerTests.cs` 中：

1. 删除测试方法 `PositiveClamp_SaturatesFlagsAfterFiveMinutes`。
2. 在 `MidLayer_AttackAndRelease_UseSameBudget` 之后追加：

```csharp
    [Fact]
    public void QuietContent_BoostsBeyondOldFifteenDbCap()
    {
        var c = new GainController(new GainControllerOptions { PreheatDurationSec = 0 });
        var (target, rate) = c.Update(-60, -60, -60, 0.0, 60.0);
        Assert.InRange(target, 43.9, 44.1);
        Assert.Equal(2.0, rate, 3);
    }

    [Fact]
    public void LoudContent_StillClampedAtMinusFifteenDb()
    {
        var c = new GainController(new GainControllerOptions { PreheatDurationSec = 0 });
        var (target, _) = c.Update(0, 0, 0, 0.0, 60.0);
        Assert.Equal(-15.0, target, 3);
    }

    [Fact]
    public void SilenceGate_StillPreventsBoost()
    {
        var c = new GainController(new GainControllerOptions { PreheatDurationSec = 0 });
        var (target, rate) = c.Update(-80, -80, -80, 0.0, 60.0);
        Assert.Equal(0.0, target, 3);
        Assert.Equal(0.0, rate, 3);
    }
```

3. 在 `ClosedLoop_ConvergesGainToTargetMinusInput` 和 `ContentDynamic10Lu_IsNotZoomedByController` 中，各有一行模拟增益限幅：

```csharp
            gain = Math.Max(-15, Math.Min(15, gain + Math.Clamp(target - gain, -2, 2)));
```

两处都替换为：

```csharp
            gain = Math.Max(-15, gain + Math.Clamp(target - gain, -2, 2));
```

4. 将 `MidLayer_AttackAndRelease_UseSameBudget` 顶部注释中的：

```csharp
        // 不用 20/1 压快放慢 —— 快压会瞬间砸穿 ±15 轨，慢放补不回来就变成常驻极限环。
```

替换为：

```csharp
        // 不用 20/1 压快放慢 —— 快压会瞬间砸穿压制下限轨，慢放补不回来就变成常驻极限环。
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --nologo --filter "FullyQualifiedName~GainControllerTests"`

Expected: `QuietContent_BoostsBeyondOldFifteenDbCap` 失败（旧实现把目标钳在 15，而不是 44）；其余新增测试应通过。

- [ ] **Step 3: 移除正向 clamp**

修改 `src/Agc/Dsp/GainController.cs`：

1. 将 `GainControllerOptions` 中的：

```csharp
    public double MaxGainDb = 15.0;
    public double MinGainDb = -15.0;
    public double PreheatDurationSec = 30.0;
    public double PreheatClampDb = 6.0;
    public double SilenceLufs = -70.0;
    public double SilenceResetSec = 10.0;
    public double ClampNotifySec = 300.0;
```

替换为：

```csharp
    /// 压制上限（负向）；正向提升不设上限（实际边界由 SilenceLufs 静音门限决定）。
    public double MinGainDb = -15.0;
    public double PreheatDurationSec = 30.0;
    public double PreheatClampDb = 6.0;
    public double SilenceLufs = -70.0;
    public double SilenceResetSec = 10.0;
```

2. 将 `MidRateDbPerSec` 注释中的：

```csharp
    /// 20 dB/s → 过冲 32-40 dB，会瞬时砸到 ±15 轨并触发内部指令 rail-pinning（= 实测"忽大忽小"极限环）。
```

替换为：

```csharp
    /// 20 dB/s → 过冲 32-40 dB，会瞬时砸到压制下限轨并触发内部指令 rail-pinning（= 实测"忽大忽小"极限环）。
```

3. 将字段：

```csharp
    private double _currentTargetDb;
    private double _silenceSeconds, _jumpSeconds, _clampSeconds;
    private bool _silenceResetPending;
```

替换为：

```csharp
    private double _currentTargetDb;
    private double _silenceSeconds, _jumpSeconds;
    private bool _silenceResetPending;
```

4. 删除 `AtPositiveClamp` 属性及其上方注释：

```csharp
    // 注：计划原为 _clampSeconds >= _o.ClampNotifySec；3000 次累加 0.1s 因浮点误差得 299.9999999999997 < 300，
    // 恰在边界（tick×3000 = 名义 300.0s）时不触发，故加 1e-6 容差（远小于 1 tick，不改变物理语义）
    public bool AtPositiveClamp => _clampSeconds + 1e-6 >= _o.ClampNotifySec;
```

5. `Reset()` 中：

```csharp
        _silenceSeconds = 0; _jumpSeconds = 0; _clampSeconds = 0;
```

替换为：

```csharp
        _silenceSeconds = 0; _jumpSeconds = 0;
```

6. 将 `Update()` 上方注释：

```csharp
    /// 闭环以**实际生效增益**（GainSmoother 当前值）为基准而不是内部指令：
    /// 指令轨与实际轨经速率限幅分离，若以内部指令做基准，指令先飙到 ±15 轨（实机
    /// gainT=+15 持续 36/51 样本且实际 gain 只到 -6）——那是积分 windup，内容切换时
    /// 指令再反打 -15，形成"忽大忽小"极限环。以实际增益做基准时状态即被限幅器钳住，
    /// 不 windup，过冲≈速率×窗滞（≤12 LU）也由 PeakLimiter 兜底。
```

替换为：

```csharp
    /// 闭环以**实际生效增益**（GainSmoother 当前值）为基准而不是内部指令：
    /// 指令轨与实际轨经速率限幅分离，若以内部指令做基准，指令会先冲到限幅轨/大幅过冲
    /// （历史实机 gainT 长期贴轨而实际 gain 远未到位）——那是积分 windup，内容切换时
    /// 指令再反打，形成"忽大忽小"极限环。以实际增益做基准时状态即被限幅器钳住，
    /// 不 windup，过冲≈速率×窗滞（≤12 LU）也由 PeakLimiter 兜底。
```

7. 预热分支中：

```csharp
                double preheatTarget = Math.Clamp(current + diff, _o.MinGainDb, _o.MaxGainDb);
```

替换为：

```csharp
                double preheatTarget = Math.Max(current + diff, _o.MinGainDb);
```

8. 常规分支中，将：

```csharp
        double target = Math.Clamp(current + diff, _o.MinGainDb, _o.MaxGainDb);

        // 正钳位计时（供 5 分钟提示）；脱离钳位清零
        if (target >= _o.MaxGainDb - 0.01) _clampSeconds += _tickPeriod; else _clampSeconds = 0;
        _currentTargetDb = target;
```

替换为：

```csharp
        double target = Math.Max(current + diff, _o.MinGainDb);
        _currentTargetDb = target;
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --nologo --filter "FullyQualifiedName~GainControllerTests"`

Expected: PASS，`Failed: 0`。

- [ ] **Step 5: 提交**

```powershell
git add src/Agc/Dsp/GainController.cs tests/Agc.Tests/GainControllerTests.cs
git commit -m "feat: remove positive AGC gain cap"
```

---

### Task 2: 删除上限提示链路与配置

**Files:**
- Modify: `src/Agc/Dsp/Pipeline.cs`
- Modify: `src/Agc/App/TrayApp.cs`
- Modify: `src/Agc/App/SettingsWindow.cs`
- Modify: `src/Agc/Config/AgcConfig.cs`
- Modify: `src/Agc/Dsp/SegmentGate.cs`
- Modify: `src/Agc/Audio/SystemVolumeBinding.cs`
- Modify: `src/Agc/Dsp/UserVolumeCurve.cs`
- Test: `tests/Agc.Tests/ConfigStoreTests.cs`

- [ ] **Step 1: 添加旧配置兼容测试**

在 `tests/Agc.Tests/ConfigStoreTests.cs` 的 `OldConfig_WithoutMutedField_DefaultsFalse` 之后追加：

```csharp
    [Fact]
    public void OldConfig_WithRemovedLowVolumeNotify_StillLoads()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path1, "{\"TargetLufs\": -14, \"LowVolumeNotify\": true }");
        var cfg = ConfigStore.Load(Path1);
        Assert.Equal(-14.0, cfg.TargetLufs);
    }
```

（该测试是兼容性回归保护，在删除属性前后都应通过。）

- [ ] **Step 2: 删除 Pipeline 的 AtPositiveClamp**

修改 `src/Agc/Dsp/Pipeline.cs`：

1. 结构体：

```csharp
    public bool Enabled, AtPositiveClamp, IsSilent, Muted;
```

替换为：

```csharp
    public bool Enabled, IsSilent, Muted;
```

2. 字段：

```csharp
    private bool _snapClamp, _snapSilent;
```

替换为：

```csharp
    private bool _snapSilent;
```

3. 删除 `Process()` 中的：

```csharp
        Volatile.Write(ref _snapClamp, _controller.AtPositiveClamp);
```

4. 删除 `Snapshot()` 中的：

```csharp
        AtPositiveClamp = Volatile.Read(ref _snapClamp),
```

- [ ] **Step 3: 删除托盘气泡与状态**

修改 `src/Agc/App/TrayApp.cs`：

1. 删除字段：

```csharp
    private bool _lowVolumeNotified;
```

2. 删除 `OnTickUi()` 末尾整块：

```csharp
        if (snap.AtPositiveClamp && _config.LowVolumeNotify && !_lowVolumeNotified)
        {
            _lowVolumeNotified = true;
            _icon.ShowBalloonTip(5000, "AGC", "内容过轻：AGC 增益已达 +15 dB 上限；可提高系统音量（最多再 +8 dB）。", ToolTipIcon.Warning);
            _config.LowVolumeNotify = false;      // 一次性；设置窗可重新开启
            ConfigStore.Save(_configPath, _config);
        }
```

修改 `src/Agc/App/SettingsWindow.cs`：

1. 删除字段：

```csharp
    private CheckBox _lowNotifyCheck = null!;
```

2. 将：

```csharp
        // 自启 / 提示 / 日志
        _autostartCheck = new CheckBox { Text = "开机自启", Checked = _config.Autostart, AutoSize = true };
        _lowNotifyCheck = new CheckBox { Text = "内容过轻提示（AGC 增益上限）", Checked = _config.LowVolumeNotify, AutoSize = true };
        _logCheck = new CheckBox { Text = "日志", Checked = _config.LoggingEnabled, AutoSize = true };
        layout.Controls.Add(_autostartCheck);
        layout.Controls.Add(_lowNotifyCheck);
        layout.Controls.Add(_logCheck);
```

替换为：

```csharp
        // 自启 / 日志
        _autostartCheck = new CheckBox { Text = "开机自启", Checked = _config.Autostart, AutoSize = true };
        _logCheck = new CheckBox { Text = "日志", Checked = _config.LoggingEnabled, AutoSize = true };
        layout.Controls.Add(_autostartCheck);
        layout.Controls.Add(_logCheck);
```

3. 在 `RefreshStatus()` 中删除：

```csharp
        string clampHint = snap.AtPositiveClamp
            ? "\n提示：内容过轻，AGC 增益已达 +15 dB 上限；可提高系统音量（最多再 +8 dB）。" : "";
```

并把该行：

```csharp
            $"\nAGC 增益：{snap.GainDb:F1} dB    输出增益：{snap.OutputGainDb:F1} dB    集成：{FormatLufs(snap.IntegratedLufs)} LUFS" + seg + clampHint;
```

替换为：

```csharp
            $"\nAGC 增益：{snap.GainDb:F1} dB    输出增益：{snap.OutputGainDb:F1} dB    集成：{FormatLufs(snap.IntegratedLufs)} LUFS" + seg;
```

4. `Save()` 中删除：

```csharp
        _config.LowVolumeNotify = _lowNotifyCheck.Checked;
```

- [ ] **Step 4: 删除配置项与过期注释**

1. `src/Agc/Config/AgcConfig.cs` 删除：

```csharp
    public bool LowVolumeNotify { get; set; } = true;
```

2. `src/Agc/Dsp/SegmentGate.cs` 将：

```csharp
    /// （GainController.AtPositiveClamp 同因加 1e-6）；容差远小于 1 tick，不改变物理语义。
```

替换为：

```csharp
    /// 容差远小于 1 tick，不改变物理语义。
```

3. `src/Agc/Audio/SystemVolumeBinding.cs` 将类注释中的：

```csharp
/// （AGC 归一之后、限幅之前），不参与 AGC 目标与 ±15 dB 限幅。
```

替换为：

```csharp
/// （AGC 归一之后、限幅之前），不参与 AGC 目标与内容归一（当前仅保留 -15 dB 压制上限）。
```

4. `src/Agc/Dsp/UserVolumeCurve.cs` 将：

```csharp
/// 该增益在 AGC 归一之后、限幅之前叠加，不占用 AGC 的 ±15 dB 内容归一余量。
```

替换为：

```csharp
/// 该增益在 AGC 归一之后、限幅之前叠加，不占用 AGC 的内容归一增益（正向无上限，仅保留 -15 dB 压制上限）。
```

- [ ] **Step 5: 运行完整测试**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --nologo`

Expected: PASS，`Failed: 0`（删除 1 个旧测试、新增 4 个测试后有 144 项）。

- [ ] **Step 6: 提交**

```powershell
git add src/Agc/Dsp/Pipeline.cs src/Agc/App/TrayApp.cs src/Agc/App/SettingsWindow.cs src/Agc/Config/AgcConfig.cs src/Agc/Dsp/SegmentGate.cs src/Agc/Audio/SystemVolumeBinding.cs src/Agc/Dsp/UserVolumeCurve.cs tests/Agc.Tests/ConfigStoreTests.cs
git commit -m "refactor: remove obsolete AGC gain-cap notification"
```

---

### Task 3: 更新文档

**Files:**
- Modify: `README.md`
- Modify: `docs/README.md`
- Modify: `docs/superpowers/specs/2026-09-03-agc-design.md`
- Modify: `docs/superpowers/specs/2026-09-22-agc-segment-mode-design.md`
- Modify: `docs/superpowers/specs/2026-12-23-agc-user-volume-decoupling-design.md`

- [ ] **Step 1: 更新根 README**

将 `README.md` 第 13 行替换为：

```markdown
- **音量控制**：跟随系统音量（任务栏/键盘音量键）。0% 静音、50% = 0 dB 基准、100% = +8 dB。系统音量是独立的输出增益，不参与 AGC 的内容归一（AGC 对轻内容的提升不设上限，仅保留 -15 dB 压制上限），所以无论视频原始响度如何，拖动滑块都产生一致的音量变化。AGC 会把内容归一到配置目标（默认 -16 LUFS；此时 50% ≈ -16 LUFS、100% ≈ -8 LUFS）。极轻内容会被大幅提升，底噪也会被一起放大。
```

- [ ] **Step 2: 在基础设计与旧设计上标注取代关系**

1. 在 `docs/superpowers/specs/2026-09-03-agc-design.md` 的“后续变更”一行末尾追加：

```markdown
2026-12-23 后续放宽：AGC 正向提升上限已取消（仅保留 -15 dB 压制上限与 -70 LUFS 静音门限），本文 §3.2/§3.3/§8 中 +15 dB 上限与“主音量过低提示”相关内容不再适用（[取消正向提升上限设计](2026-12-23-agc-unbounded-boost-design.md)）。
```

2. 在 `docs/superpowers/specs/2026-12-23-agc-user-volume-decoupling-design.md` 的“状态”行后新增一行：

```markdown
- 后续变更：2026-12-23 取消正向提升上限（[设计](2026-12-23-agc-unbounded-boost-design.md)）；本文中关于 +15 dB 提升上限、±15 dB 内容归一及“内容过轻/主音量过低”提示的表述不再适用（仅保留 -15 dB 压制上限与 -70 LUFS 静音门限）。
```

3. 在 `docs/superpowers/specs/2026-09-22-agc-segment-mode-design.md` 的“后续变更”一行末尾追加：

```markdown
2026-12-23 后续放宽：正向提升上限已取消，主音量过低提示已移除（[设计](2026-12-23-agc-unbounded-boost-design.md)）。
```

- [ ] **Step 3: 更新文档索引**

1. 在 `docs/README.md` 的“想了解什么，读哪篇”表格中，音量映射一行之后加入：

```markdown
| 极轻内容为什么能持续提升、增益上限怎么处理 | [`superpowers/specs/2026-12-23-agc-unbounded-boost-design.md`](superpowers/specs/2026-12-23-agc-unbounded-boost-design.md) |
```

2. 在“文档清单”表格末尾加入：

```markdown
| `specs/2026-12-23-agc-unbounded-boost-design.md` | 设计 | 2026-12-23 | 已实施 | 取消 AGC 正向提升上限 |
| `plans/2026-12-23-agc-unbounded-boost.md` | 计划 | 2026-12-23 | 已执行 | TDD 实施步骤 |
```

- [ ] **Step 4: 检查文档无残留矛盾**

Run: `git grep -n -E "MaxGainDb|AtPositiveClamp|LowVolumeNotify" -- src tests; git grep -n "极轻内容若 AGC 已达 +15 dB 上限" -- README.md docs`

Expected: `src/tests` 无匹配；README/docs 不再出现旧上限提示句（历史计划文档除外）。

- [ ] **Step 5: 提交**

```powershell
git add README.md docs/README.md docs/superpowers/specs/2026-09-03-agc-design.md docs/superpowers/specs/2026-09-22-agc-segment-mode-design.md docs/superpowers/specs/2026-12-23-agc-user-volume-decoupling-design.md
git commit -m "docs: document unlimited AGC boost"
```

---

### Task 4: 全量验证

**Files:**
- 无代码改动

- [ ] **Step 1: 运行完整测试**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --nologo`

Expected: 144 项通过，`Failed: 0`。

- [ ] **Step 2: 构建 Release（避开正在运行的 Agc.exe 文件锁）**

Run:

```powershell
dotnet build src/Agc/Agc.csproj --nologo -c Release -o "$env:TEMP\agc-unbounded-verify"
```

Expected: 0 warnings, 0 errors。

- [ ] **Step 3: 真机验证（需要重启 Agc.exe）**

1. 播放需要超过 +15 dB 提升的极轻内容，确认 AGC 增益继续上升并趋近目标（响应受预热/速率限制，可能需要数十秒）；
2. 播放响内容，确认最多仍只压 15 dB；
3. 播放静音/低于 -70 LUFS 的近静音段，确认不被大幅提升；
4. 设置窗口不再出现“内容过轻提示”复选框，保存正常；
5. 旧配置含 `LowVolumeNotify` 时启动正常；
6. 查看 `%LOCALAPPDATA%\AGC\logs\agc.log`，确认 `gainT` 可以超过 15 dB，且极轻内容最终接近目标。

- [ ] **Step 4: 检查 git 状态**

Run: `git status --short`

Expected: 只剩原有未跟踪的 `review_diff.txt`。