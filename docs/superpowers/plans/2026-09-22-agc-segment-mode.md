# AGC 分段调音（Segment Mode）Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 每段音频开始时调一次音量（段头 5s 活跃期归位），之后增益冻结直到新段开始；三��段边界信号源（静音间隙/SMTC/会话）各自带开关，默认启用，设置界面可关回旧实时模式。

**Architecture:** 新增纯逻辑 `SegmentGate` 段状态机串在 `Pipeline.Tick()` 决策路径最前端：Active（段头活跃期）走现有 `GainController` 实时归位，其余状态增益目标锁死（rate=0）；`GainController.Update` 增加 `frozenHold` 参数实现冻结（用户拖音量的跟随窗口内自动解冻）。②SMTC（WinRT）与③WASAPI 会话轮询两个薄壳信号源从任意线程报边界，经 Interlocked pending 标志汇入 Tick 节拍。

**Tech Stack:** C# / .NET 8（TFM 升至 `net8.0-windows10.0.19041.0` 以用 WinRT SMTC）、NAudio 2.2.1、WinForms、xUnit。

**设计依据:** [docs/superpowers/specs/2026-09-22-agc-segment-mode-design.md](../specs/2026-09-22-agc-segment-mode-design.md)

**测试命令（全仓根目录执行）:** `dotnet test tests/Agc.Tests/Agc.Tests.csproj`

---

## File Structure

**Create:**

| 文件 | 职责 |
|---|---|
| `src/Agc/Dsp/SegmentGate.cs` | 段状态机 + ①静音间隙检测 + ②③边界事件汇入与按来源过滤（纯逻辑） |
| `src/Agc/Audio/BoundaryDebouncer.cs` | 触发合并（1s 窗口），SMTC 多事件合并为一次边界 |
| `src/Agc/Audio/SmtcSegmentSource.cs` | ② SMTC 媒体项变更信号源（WinRT 薄壳 + `SmtcHeuristics` 纯函数） |
| `src/Agc/Audio/SessionSegmentSource.cs` | ③ WASAPI 会话起播信号源（200ms 轮询薄壳 + `SessionActivityTracker` 纯逻辑） |
| `tests/Agc.Tests/SegmentGateTests.cs` | 状态机单测 |
| `tests/Agc.Tests/BoundaryDebouncerTests.cs` | 防抖与 SMTC 启发式单测 |
| `tests/Agc.Tests/SessionActivityTrackerTests.cs` | 会话活性差异单测 |

**Modify:**

| 文件 | 改动 |
|---|---|
| `src/Agc/Dsp/GainController.cs:80-83` | `Update(...)` 增加 `bool frozenHold = false` 参数与冻结分支 |
| `src/Agc/Dsp/Pipeline.cs` | 构造函数加 `SegmentGate`；Tick 消费段状态；`NotifySegmentBoundary`；`PipelineStats.SegmentState` |
| `src/Agc/Config/AgcConfig.cs` | 5 个新配置字段 |
| `src/Agc/Config/ConfigStore.cs:51-54` | `Clamp` 增加新字段范围 |
| `src/Agc/App/SettingsWindow.cs` | 分段调音设置区 + 段状态显示 + 热生效 |
| `src/Agc/App/TrayApp.cs:24-28,66` | 构造函数接线两个信号源并传入 SettingsWindow |
| `src/Agc/Program.cs` | 组装 gate/信号源/生命周期 |
| `src/Agc/Agc.csproj:5` | TFM → `net8.0-windows10.0.19041.0` |
| `tests/Agc.Tests/Agc.Tests.csproj:3` | TFM → `net8.0-windows10.0.19041.0` |
| `tests/Agc.Tests/PipelineTests.cs:10-17` | `New()` 加 gate 参数（默认禁用，旧行为回归保留） |
| `tests/Agc.Tests/PipelinePumpTests.cs:53` | 传禁用 gate（该测试专测实时模式，行为必须不变） |
| `README.md` | 使用说明补分段调音一句 |

---

### Task 1: SegmentGate 状态机——静音间隙段边界（①）

**Files:**
- Create: `src/Agc/Dsp/SegmentGate.cs`
- Test: `tests/Agc.Tests/SegmentGateTests.cs`

- [ ] **Step 1: 写失败测试**

创建 `tests/Agc.Tests/SegmentGateTests.cs`：

```csharp
using Agc.Dsp;
using Xunit;

namespace Agc.Tests;

public class SegmentGateTests
{
    private const double TickSec = 0.1;
    private const double Loud = -20.0;                 // 远高于门限 -60 且越过起始线 -55
    private const double Quiet = double.NegativeInfinity;

    private static SegmentGate NewGate(double gapSec = 1.0)
        => new(new SegmentGateOptions { SilenceGapSec = gapSec }, TickSec);

    private static void Run(SegmentGate g, double lufs, double seconds)
    {
        int n = (int)(seconds / TickSec);
        for (int i = 0; i < n; i++) g.Tick(lufs);
    }

    [Fact]
    public void StartupSound_EntersActiveThenFreezesAfterHeadWindow()
    {
        var g = NewGate();
        Assert.Equal(SegmentState.Listening, g.State);
        Run(g, Loud, 0.3);
        Assert.Equal(SegmentState.Active, g.State);
        Assert.True(g.ConsumeSegmentStart(), "段开始应产生一次性消费标记");
        Assert.False(g.ConsumeSegmentStart(), "消费一次即清");
        Run(g, Loud, 5.0);                             // 段头活跃期 5s
        Assert.Equal(SegmentState.Frozen, g.State);
    }

    [Fact]
    public void LongSilenceThenOnset_StartsNewSegment()
    {
        var g = NewGate(gapSec: 1.0);
        Run(g, Loud, 6.0);
        Assert.Equal(SegmentState.Frozen, g.State);
        Run(g, Quiet, 1.5);                            // 静音 ≥ 1s
        Assert.Equal(SegmentState.Armed, g.State);
        Assert.False(g.ConsumeSegmentStart());
        Run(g, Loud, 0.2);                             // 恢复有声 → 新段
        Assert.Equal(SegmentState.Active, g.State);
        Assert.True(g.ConsumeSegmentStart());
    }

    [Fact]
    public void ShortGap_DoesNotStartNewSegment()
    {
        var g = NewGate(gapSec: 1.0);
        Run(g, Loud, 6.0);
        Assert.Equal(SegmentState.Frozen, g.State);
        Run(g, Quiet, 0.5);                            // 短于 N 的间歇（对白换气）
        Run(g, Loud, 0.2);
        Assert.Equal(SegmentState.Frozen, g.State);    // 仍冻结，不重调
        Assert.False(g.ConsumeSegmentStart());
    }

    [Fact]
    public void Armed_RequiresOnsetMarginToStart()
    {
        var g = NewGate(gapSec: 1.0);
        Run(g, Loud, 6.0);
        Run(g, Quiet, 1.5);
        Assert.Equal(SegmentState.Armed, g.State);
        Run(g, -58.0, 1.0);                            // 回差带内（-60 ~ -55）：不算恢复
        Assert.Equal(SegmentState.Armed, g.State);
        Run(g, -50.0, 0.2);                            // 越过 -55 起始线
        Assert.Equal(SegmentState.Active, g.State);
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --filter SegmentGateTests`
Expected: 编译失败，`The type or namespace name 'SegmentGate' could not be found`

- [ ] **Step 3: 实现 SegmentGate**

创建 `src/Agc/Dsp/SegmentGate.cs`：

```csharp
namespace Agc.Dsp;

public enum SegmentState { Listening, Armed, Active, Frozen }

public sealed class SegmentGateOptions
{
    public bool Enabled = true;
    /// 静音持续 ≥ N 秒视为段边界（设置范围 3–60s）
    public double SilenceGapSec = 10.0;
    /// 静音电平门限（LUFS，设置范围 -80–-40）
    public double SilenceGateLufs = -60.0;
    /// 起始确认回差：超过门限 +5 dB 才算“恢复有声”（防门限附近抖动）
    public double OnsetMarginDb = 5.0;
    /// 段头活跃期时长（s）：内允许实时归位，到点冻结
    public double HeadWindowSec = 5.0;
    /// ②SMTC 媒体切换信号开关
    public bool UseSmtc = true;
    /// ③会话起播信号开关
    public bool UseSessionEvents = true;
}

/// 分段状态机（①静音间隙内置；②③外部信号经 NotifyBoundary 汇入，见后续任务）。
/// 纯逻辑、无音频依赖：每 100ms 由 Pipeline.Tick 喂一次瞬时响度（NaN 视为无声）。
/// 状态语义：
///   Listening 起步（无段）→ 有声即首段 Active；
///   Armed 已确认 ≥N 秒静音、等待恢复（起始需越过门限+回差）；
///   Active 段头活跃期（只累计有声时间，起播缓冲静音不耗窗口）；
///   Frozen 增益冻结，直到静音 ≥N（→Armed）或外部边界事件。
public sealed class SegmentGate
{
    private readonly SegmentGateOptions _o;
    private readonly double _tickPeriod;
    private double _silenceSec;
    private double _headSec;
    private bool _startPending;

    public SegmentGate(SegmentGateOptions options, double tickPeriodSec = 0.1)
    {
        _o = options;
        _tickPeriod = tickPeriodSec;
    }

    /// 运行期热改参数（设置窗保存时直写），Tick 每次现读
    public SegmentGateOptions Options => _o;
    public bool Enabled => _o.Enabled;
    public SegmentState State { get; private set; } = SegmentState.Listening;

    /// 进入 Active 的一次性标记（供 Pipeline 重置集成窗）；消费即清。
    public bool ConsumeSegmentStart()
    {
        bool v = _startPending;
        _startPending = false;
        return v;
    }

    public void Reset()
    {
        State = SegmentState.Listening;
        _silenceSec = 0;
        _headSec = 0;
        _startPending = false;
    }

    /// 控制线程每 100ms 调用。momentaryLufs：增益后瞬时响度（NaN/低于门限 = 无声）。
    public void Tick(double momentaryLufs)
    {
        if (!_o.Enabled) { Reset(); return; }

        bool silent = !double.IsFinite(momentaryLufs) || momentaryLufs < _o.SilenceGateLufs;
        if (silent) _silenceSec += _tickPeriod; else _silenceSec = 0;

        switch (State)
        {
            case SegmentState.Listening:
                // 尚无段（启动/旁路恢复后）：任何有声即视为第一段开始
                if (!silent) EnterActive();
                else if (_silenceSec >= _o.SilenceGapSec) State = SegmentState.Armed;
                break;
            case SegmentState.Armed:
                // 已确认 ≥N 秒静音：需超过门限 + 回差才认定“恢复有声”
                if (double.IsFinite(momentaryLufs) &&
                    momentaryLufs >= _o.SilenceGateLufs + _o.OnsetMarginDb)
                    EnterActive();
                break;
            case SegmentState.Active:
                if (!silent) _headSec += _tickPeriod;
                if (_silenceSec >= _o.SilenceGapSec) State = SegmentState.Armed;
                else if (_headSec >= _o.HeadWindowSec) State = SegmentState.Frozen;
                break;
            case SegmentState.Frozen:
                if (_silenceSec >= _o.SilenceGapSec) State = SegmentState.Armed;
                break;
        }
    }

    private void EnterActive()
    {
        State = SegmentState.Active;
        _headSec = 0;
        _silenceSec = 0;
        _startPending = true;
    }
}
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --filter SegmentGateTests`
Expected: PASS（4 个测试）

- [ ] **Step 5: 提交**

```bash
git add src/Agc/Dsp/SegmentGate.cs tests/Agc.Tests/SegmentGateTests.cs
git commit -m "feat: SegmentGate 段状态机（静音间隙段边界）"
```

---

### Task 2: SegmentGate——②③ 外部边界事件与按来源过滤

**Files:**
- Modify: `src/Agc/Dsp/SegmentGate.cs`
- Test: `tests/Agc.Tests/SegmentGateTests.cs`

- [ ] **Step 1: 写失败测试**

向 `tests/Agc.Tests/SegmentGateTests.cs` 类内追加：

```csharp
    [Fact]
    public void BoundaryEvent_FromFrozen_OpensNewSegment()
    {
        var g = NewGate();
        Run(g, Loud, 6.0);
        Assert.Equal(SegmentState.Frozen, g.State);
        g.NotifyBoundary(SegmentBoundarySource.Smtc);
        g.Tick(Loud);
        Assert.Equal(SegmentState.Active, g.State);
        Assert.True(g.ConsumeSegmentStart());
    }

    [Fact]
    public void BoundaryEvent_Burst_CollapsesToOneSegmentStart()
    {
        var g = NewGate();
        g.NotifyBoundary(SegmentBoundarySource.Smtc);
        g.NotifyBoundary(SegmentBoundarySource.Smtc);
        g.NotifyBoundary(SegmentBoundarySource.AudioSession);
        g.Tick(Loud);
        Assert.True(g.ConsumeSegmentStart());
        Run(g, Loud, 0.5);
        Assert.False(g.ConsumeSegmentStart(), "多次触发应合并为一次段开始");
    }

    [Fact]
    public void BoundaryEvent_DuringActive_RestartsHeadWindow()
    {
        var g = NewGate();
        Run(g, Loud, 3.0);                             // 活跃期内（head 2.9s < 5s）
        Assert.Equal(SegmentState.Active, g.State);
        g.NotifyBoundary(SegmentBoundarySource.AudioSession);
        g.Tick(Loud);                                  // 重开活跃期
        Assert.True(g.ConsumeSegmentStart());
        Run(g, Loud, 5.0);                             // 从头再数 5s 才冻结
        Assert.Equal(SegmentState.Frozen, g.State);
    }

    [Fact]
    public void DisabledSource_IsIgnored()
    {
        var g = NewGate();
        g.Options.UseSmtc = false;
        g.Options.UseSessionEvents = false;
        Run(g, Loud, 6.0);
        Assert.Equal(SegmentState.Frozen, g.State);
        g.NotifyBoundary(SegmentBoundarySource.Smtc);
        g.NotifyBoundary(SegmentBoundarySource.AudioSession);
        Run(g, Loud, 0.5);
        Assert.Equal(SegmentState.Frozen, g.State);
        Assert.False(g.ConsumeSegmentStart());
    }

    [Fact]
    public void DisabledGate_StaysListeningAndIgnoresEverything()
    {
        var g = NewGate();
        g.Options.Enabled = false;
        g.NotifyBoundary(SegmentBoundarySource.Smtc);
        Run(g, Loud, 3.0);
        Assert.Equal(SegmentState.Listening, g.State);
        Assert.False(g.ConsumeSegmentStart());
    }
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --filter SegmentGateTests`
Expected: 编译失败，`'SegmentGate' does not contain a definition for 'NotifyBoundary'` 与 `SegmentBoundarySource` 未找到

- [ ] **Step 3: 实现边界事件汇入**

对 `src/Agc/Dsp/SegmentGate.cs` 做三处修改：

（a）在 `public enum SegmentState ...` 之前加枚举：

```csharp
/// 边界信号来源（供按来源过滤开关使用）
public enum SegmentBoundarySource { Smtc, AudioSession }
```

（b）`_startPending` 字段后加一个字段，并在 `Reset()` 的 `_startPending = false;` 之后加一行清标志：

```csharp
    private int _boundaryPending;
```

`Reset()` 完整实现变为：

```csharp
    public void Reset()
    {
        State = SegmentState.Listening;
        _silenceSec = 0;
        _headSec = 0;
        _startPending = false;
        Interlocked.Exchange(ref _boundaryPending, 0);
    }
```

（c）`Tick` 方法开头（`bool silent = ...` 之后、`switch (State)` 之前）插入边界分支，并新增 `NotifyBoundary` 方法：

```csharp
        // ②③ 边界事件：任意状态直接开新段（重开段头活跃期，不需要先静音）
        if (Interlocked.Exchange(ref _boundaryPending, 0) == 1) { EnterActive(); return; }
```

```csharp
    /// 外部信号源（②SMTC / ③会话）报“新音频开始”；任意线程可调。
    /// 冲击吸收：窗口内的多次触发合并为一次（pending 标志，Tick 节拍消费）。
    public void NotifyBoundary(SegmentBoundarySource source)
    {
        if (!_o.Enabled) return;
        if (source == SegmentBoundarySource.Smtc && !_o.UseSmtc) return;
        if (source == SegmentBoundarySource.AudioSession && !_o.UseSessionEvents) return;
        Interlocked.Exchange(ref _boundaryPending, 1);
    }
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --filter SegmentGateTests`
Expected: PASS（9 个测试）

- [ ] **Step 5: 提交**

```bash
git add src/Agc/Dsp/SegmentGate.cs tests/Agc.Tests/SegmentGateTests.cs
git commit -m "feat: SegmentGate 外部边界事件汇入与按来源过滤"
```

---

### Task 3: GainController 冻结指令（frozenHold）

**Files:**
- Modify: `src/Agc/Dsp/GainController.cs:80-83`
- Test: `tests/Agc.Tests/GainControllerTests.cs`

- [ ] **Step 1: 写失败测试**

向 `tests/Agc.Tests/GainControllerTests.cs` 类内追加：

```csharp
    [Fact]
    public void FrozenHold_LocksTargetAtActualGain()
    {
        var c = New();
        // 内容很响（实时模式会压低 6 dB），但冻结：目标锁死在实际增益、速率为 0
        var (target, rate) = c.Update(-10, -10, -10, 2.0, 100.0, frozenHold: true);
        Assert.Equal(2.0, target, 3);
        Assert.Equal(0.0, rate, 3);
    }

    [Fact]
    public void FrozenHold_LiftsDuringUserTargetChange_ThenRefreezes()
    {
        var c = New();
        var (t1, r1) = c.Update(-16, -16, -16, 5.0, 100.0, frozenHold: true);
        Assert.Equal(5.0, t1, 3);
        Assert.Equal(0.0, r1, 3);

        c.SetTargetLufs(-20);                          // 用户拖系统音量
        var (_, r2) = c.Update(-16, -16, -16, 5.0, 100.1, frozenHold: true);
        Assert.Equal(8.0, r2, 3);                      // 解冻：快速跟随（TransitionRateDbPerSec）

        var (t3, r3) = c.Update(-16, -16, -16, 5.0, 106.0, frozenHold: true);
        Assert.Equal(5.0, t3, 3);                      // 5s 跟随窗口后重新冻结
        Assert.Equal(0.0, r3, 3);
    }
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --filter GainControllerTests`
Expected: 编译失败，`No overload for method 'Update' takes 6 arguments`

- [ ] **Step 3: 实现冻结分支**

修改 `src/Agc/Dsp/GainController.cs` 的 `Update` 方法。签名（原 80-83 行）：

```csharp
    public (double TargetDb, double MaxRateDbPerSec) Update(
        double momentaryLufs, double shortTermLufs, double integratedLufs,
        double actualGainDb, double elapsedSeconds)
    {
```

改为：

```csharp
    public (double TargetDb, double MaxRateDbPerSec) Update(
        double momentaryLufs, double shortTermLufs, double integratedLufs,
        double actualGainDb, double elapsedSeconds, bool frozenHold = false)
    {
```

在方法体中目标变化检测块（`if (_o.TargetLufs != _lastTargetLufs) { ... }`）之后、静音分支（`// 静音：连续 < -70 LUFS ...`）之前插入：

```csharp
        // 分段模式冻结期：目标锁死在当前实际增益、速率 0（内容响度波动不驱动增益）。
        // 唯一例外：用户目标变化（拖系统音量）后的快速跟随窗口内照常调整——用户指令必须
        // 跟手；窗口到期自动重新冻结。
        if (frozenHold && elapsedSeconds >= _transitionUntil)
            return (current, 0.0);
```

（其余代码一字不动；`_transitionUntil` 初始 -1 ⇒ 无用户操作时冻结恒生效。）

- [ ] **Step 4: 运行测试确认通过（含回归）**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --filter GainControllerTests`
Expected: PASS（原有测试 + 2 个新测试）

- [ ] **Step 5: 提交**

```bash
git add src/Agc/Dsp/GainController.cs tests/Agc.Tests/GainControllerTests.cs
git commit -m "feat: GainController 冻结指令（拖音量跟随窗口内自动解冻）"
```

---

### Task 4: Pipeline 集成 SegmentGate

**Files:**
- Modify: `src/Agc/Dsp/Pipeline.cs`（全文件替换见下）
- Modify: `tests/Agc.Tests/PipelineTests.cs:10-17`
- Modify: `tests/Agc.Tests/PipelinePumpTests.cs:53`
- Test: `tests/Agc.Tests/PipelineTests.cs`

- [ ] **Step 1: 写失败测试**

先改 `tests/Agc.Tests/PipelineTests.cs` 的 `New()`（10-17 行）为（保留旧行为回归——gate 默认禁用）：

```csharp
    private static Pipeline New(SegmentGate? gate = null)
    {
        var meter = new LoudnessMeter(new KWeighting());
        var controller = new GainController(new GainControllerOptions());
        var smoother = new GainSmoother(Fs);
        var limiter = new PeakLimiter(Fs);
        gate ??= new SegmentGate(new SegmentGateOptions { Enabled = false });
        return new Pipeline(meter, controller, smoother, limiter, gate);
    }
```

并追加测试辅助与两个新测试：

```csharp
    private static void PumpSound(Pipeline pipe, double seconds)
    {
        int frames = Fs / 10;                          // 100ms 块
        var rng = new Random(4242);
        int n = (int)(seconds * 10);
        for (int i = 0; i < n; i++)
        {
            var l = new float[frames];
            var r = new float[frames];
            for (int s = 0; s < frames; s++)
            {
                l[s] = (float)((rng.NextDouble() * 2 - 1) * 0.1);
                r[s] = (float)((rng.NextDouble() * 2 - 1) * 0.1);
            }
            pipe.Process(new[] { l, r }, frames);
            pipe.Tick();
        }
    }

    [Fact]
    public void SegmentMode_BoundaryReopensSegment()
    {
        var pipe = New(new SegmentGate(new SegmentGateOptions { SilenceGapSec = 1.0 }));
        PumpSound(pipe, 6.0);                          // 活跃期 5s → 冻结
        Assert.Equal(SegmentState.Frozen, pipe.Snapshot().SegmentState);
        pipe.NotifySegmentBoundary(SegmentBoundarySource.Smtc);
        pipe.Tick();
        Assert.Equal(SegmentState.Active, pipe.Snapshot().SegmentState);
    }

    [Fact]
    public void RealtimeMode_GateDisabled_KeepsListening()
    {
        var pipe = New();                              // gate 禁用 = 实时模式
        PumpSound(pipe, 8.0);
        Assert.Equal(SegmentState.Listening, pipe.Snapshot().SegmentState);
    }
```

同时把 `tests/Agc.Tests/PipelinePumpTests.cs:53` 的构造改为（该测试专测实时模式的动力学，行为必须不变）：

```csharp
        var pipeline = new Pipeline(meter, controller, smoother, limiter,
            new SegmentGate(new SegmentGateOptions { Enabled = false }));
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj`
Expected: 编译失败，`'Pipeline' does not contain a definition for 'NotifySegmentBoundary'` 等

- [ ] **Step 3: 实现 Pipeline 集成**

用以下内容整体替换 `src/Agc/Dsp/Pipeline.cs`：

```csharp
namespace Agc.Dsp;

public struct PipelineStats
{
    public double MomentaryLufs, ShortTermLufs, IntegratedLufs, GainDb, TargetDb;
    public bool Enabled, AtPositiveClamp, IsSilent, Muted;
    public SegmentState SegmentState;
}

public sealed class Pipeline
{
    private readonly LoudnessMeter _meter;
    private readonly GainController _controller;
    private readonly GainSmoother _smoother;
    private readonly PeakLimiter _limiter;
    private readonly SegmentGate _gate;
    private readonly double _tickPeriod;

    // 跨线程共享（音频线程写/读、控制线程写），一律用 Volatile 操作
    private bool _enabled = true;
    private bool _muted;
    private double _targetDb;
    private double _maxRateDbPerSec;
    private double _elapsed;
    private double _snapMomentary, _snapShort, _snapIntegrated, _snapGain, _snapTarget;
    private bool _snapClamp, _snapSilent;
    private int _snapSegmentState;

    public Pipeline(LoudnessMeter meter, GainController controller, GainSmoother smoother,
        PeakLimiter limiter, SegmentGate gate)
    {
        _meter = meter; _controller = controller; _smoother = smoother; _limiter = limiter;
        _gate = gate;
        _tickPeriod = 0.1;
    }

    /// 设置窗热改分段参数用（SegmentGateOptions 直写）
    public SegmentGate Gate => _gate;

    /// 外部边界信号（②SMTC / ③会话）：任意线程可调，Tick 节拍消费（冲击吸收在 gate 内）
    public void NotifySegmentBoundary(SegmentBoundarySource source) => _gate.NotifyBoundary(source);

    public bool Enabled
    {
        get => Volatile.Read(ref _enabled);
        set
        {
            Volatile.Write(ref _enabled, value);
            if (value) ResetAfterBypass();
        }
    }

    // —— 音频回调线程 ——
    public void Process(float[][] channels, int frameCount)
    {
        if (Volatile.Read(ref _muted))
        {
            // 静音：输出全零（仍写环 → 渲染端拿到静音），不测响度、不动增益
            for (int c = 0; c < channels.Length; c++)
                Array.Clear(channels[c], 0, frameCount);
            return;
        }
        if (!Volatile.Read(ref _enabled))
        {
            _smoother.Reset();     // 旁路：完全直通
            return;
        }
        _smoother.Apply(channels, frameCount, Volatile.Read(ref _targetDb), Volatile.Read(ref _maxRateDbPerSec));
        _meter.Process(channels, frameCount);   // 闭环：测量点在增益之后
        _limiter.Process(channels, frameCount); // 最后限幅
        Volatile.Write(ref _snapGain, _smoother.CurrentGainDb);
        Volatile.Write(ref _snapTarget, Volatile.Read(ref _targetDb));
        Volatile.Write(ref _snapMomentary, _meter.MomentaryLUFS);
        Volatile.Write(ref _snapShort, _meter.ShortTermLUFS);
        Volatile.Write(ref _snapIntegrated, _meter.IntegratedLUFS);
        Volatile.Write(ref _snapClamp, _controller.AtPositiveClamp);
        Volatile.Write(ref _snapSilent, _meter.IsSilentBlock);
    }

    // —— 控制线程（每 100ms） ——
    public void Tick()
    {
        if (!Volatile.Read(ref _enabled)) return;
        _elapsed += _tickPeriod;

        // 分段模式：段状态机先行。Active（段头活跃期）→ 实时归位；其余状态冻结。
        // gate 禁用（实时模式）时 State 恒 Listening 且 Enabled=false → frozenHold=false，
        // 控制器行为与旧实时模式逐条一致。
        _gate.Tick(_meter.MomentaryLUFS);
        if (_gate.ConsumeSegmentStart())
        {
            _meter.ResetIntegrated();   // 新段：清掉上一段内容的集成基准，避免陈旧基准误配增益
        }
        bool frozenHold = _gate.Enabled && _gate.State != SegmentState.Active;
        Volatile.Write(ref _snapSegmentState, (int)_gate.State);

        // 传入实际生效增益（GainSmoother 当前值）作为闭环基准，而非控制器内部指令：
        // 指令与实际经速率限幅解耦，以指令为基准会 windup 到 ±15 轨（实机律动→忽大忽小根因）
        var (target, rate) = _controller.Update(
            _meter.MomentaryLUFS, _meter.ShortTermLUFS, _meter.IntegratedLUFS,
            _smoother.CurrentGainDb, _elapsed, frozenHold);
        if (_controller.ConsumeSilenceReset())
        {
            _meter.ResetIntegrated();
        }
        Volatile.Write(ref _targetDb, target);
        Volatile.Write(ref _maxRateDbPerSec, rate);
    }

    public void SetTargetLufs(double lufs) => _controller.SetTargetLufs(lufs);

    /// 静音：输出全零（0% 目标）；恢复时从零增益+干净集成窗重新起步，避免爆音/旧基准拖尾
    public void SetMute(bool m)
    {
        bool was = Volatile.Read(ref _muted);
        Volatile.Write(ref _muted, m);
        if (was && !m) ResetAfterBypass();
    }

    public PipelineStats Snapshot() => new()
    {
        MomentaryLufs = Volatile.Read(ref _snapMomentary),
        ShortTermLufs = Volatile.Read(ref _snapShort),
        IntegratedLufs = Volatile.Read(ref _snapIntegrated),
        GainDb = Volatile.Read(ref _snapGain),
        TargetDb = Volatile.Read(ref _snapTarget),
        Enabled = Volatile.Read(ref _enabled),
        AtPositiveClamp = Volatile.Read(ref _snapClamp),
        IsSilent = Volatile.Read(ref _snapSilent),
        Muted = Volatile.Read(ref _muted),
        SegmentState = (SegmentState)Volatile.Read(ref _snapSegmentState)
    };

    public void ResetAfterBypass()
    {
        _smoother.Reset();
        _controller.Reset();
        _meter.ResetIntegrated();
        _gate.Reset();
    }
}
```

- [ ] **Step 4: 运行测试确认通过（全量回归）**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj`
Expected: PASS（全部测试；PipelinePumpTests 动力学回归不变）

- [ ] **Step 5: 提交**

```bash
git add src/Agc/Dsp/Pipeline.cs tests/Agc.Tests/PipelineTests.cs tests/Agc.Tests/PipelinePumpTests.cs
git commit -m "feat: Pipeline 集成 SegmentGate（段头活跃期归位，段内冻结）"
```

---

### Task 5: 配置字段与持久化

**Files:**
- Modify: `src/Agc/Config/AgcConfig.cs`
- Modify: `src/Agc/Config/ConfigStore.cs:51-54`
- Test: `tests/Agc.Tests/ConfigStoreTests.cs`

- [ ] **Step 1: 写失败测试**

向 `tests/Agc.Tests/ConfigStoreTests.cs` 类内追加：

```csharp
    [Fact]
    public void SegmentFields_DefaultAndRoundTrip()
    {
        var cfg = new AgcConfig
        {
            SegmentModeEnabled = false,
            SegmentSilenceGapSec = 20,
            SegmentSilenceGateLufs = -50,
            SegmentUseSmtc = false,
            SegmentUseSessionEvents = false,
        };
        ConfigStore.Save(Path1, cfg);
        var loaded = ConfigStore.Load(Path1);
        Assert.False(loaded.SegmentModeEnabled);
        Assert.Equal(20.0, loaded.SegmentSilenceGapSec, 3);
        Assert.Equal(-50.0, loaded.SegmentSilenceGateLufs, 3);
        Assert.False(loaded.SegmentUseSmtc);
        Assert.False(loaded.SegmentUseSessionEvents);
    }

    [Fact]
    public void OldConfig_WithoutSegmentFields_Defaults()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path1, "{\"TargetLufs\": -16, \"Autostart\": false }");
        var cfg = ConfigStore.Load(Path1);
        Assert.True(cfg.SegmentModeEnabled);
        Assert.Equal(10.0, cfg.SegmentSilenceGapSec, 3);
        Assert.Equal(-60.0, cfg.SegmentSilenceGateLufs, 3);
        Assert.True(cfg.SegmentUseSmtc);
        Assert.True(cfg.SegmentUseSessionEvents);
    }

    [Fact]
    public void SegmentFields_ClampedOnLoad()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path1, "{\"SegmentSilenceGapSec\": 100, \"SegmentSilenceGateLufs\": -10 }");
        var cfg = ConfigStore.Load(Path1);
        Assert.Equal(60.0, cfg.SegmentSilenceGapSec, 3);
        Assert.Equal(-40.0, cfg.SegmentSilenceGateLufs, 3);
    }
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --filter ConfigStoreTests`
Expected: 编译失败，`'AgcConfig' does not contain a definition for 'SegmentModeEnabled'`

- [ ] **Step 3: 实现配置字段与 Clamp**

`src/Agc/Config/AgcConfig.cs` 整体替换为：

```csharp
namespace Agc.Config;

public sealed class AgcConfig
{
    public double TargetLufs { get; set; } = -16;
    public bool Muted { get; set; } = false;
    public string OutputDeviceId { get; set; } = "";
    public bool Autostart { get; set; } = false;
    public bool LowVolumeNotify { get; set; } = true;
    public bool LoggingEnabled { get; set; } = true;
    public bool FirstRunCompleted { get; set; } = false;

    // —— 分段调音（Segment Mode）：每段音频开始时调一次，之后增益冻结 ——
    public bool SegmentModeEnabled { get; set; } = true;
    public double SegmentSilenceGapSec { get; set; } = 10;
    public double SegmentSilenceGateLufs { get; set; } = -60;
    public bool SegmentUseSmtc { get; set; } = true;
    public bool SegmentUseSessionEvents { get; set; } = true;
}
```

`src/Agc/Config/ConfigStore.cs` 的 `Clamp` 方法（51-54 行）改为：

```csharp
    private static void Clamp(AgcConfig cfg)
    {
        cfg.TargetLufs = Math.Clamp(cfg.TargetLufs, -30, -8);
        cfg.SegmentSilenceGapSec = Math.Clamp(cfg.SegmentSilenceGapSec, 3, 60);
        cfg.SegmentSilenceGateLufs = Math.Clamp(cfg.SegmentSilenceGateLufs, -80, -40);
    }
```

- [ ] **Step 4: 运行测试确认通过（含回归）**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --filter ConfigStoreTests`
Expected: PASS（原有 + 3 个新测试）

- [ ] **Step 5: 提交**

```bash
git add src/Agc/Config/AgcConfig.cs src/Agc/Config/ConfigStore.cs tests/Agc.Tests/ConfigStoreTests.cs
git commit -m "feat: 分段调音配置字段（默认开启，范围钳制）"
```

---

### Task 6: BoundaryDebouncer 与 SmtcHeuristics 纯逻辑

**Files:**
- Create: `src/Agc/Audio/BoundaryDebouncer.cs`
- Test: `tests/Agc.Tests/BoundaryDebouncerTests.cs`

- [ ] **Step 1: 写失败测试**

创建 `tests/Agc.Tests/BoundaryDebouncerTests.cs`：

```csharp
using Agc.Audio;
using Xunit;

namespace Agc.Tests;

public class BoundaryDebouncerTests
{
    [Fact]
    public async Task BurstOfTriggers_FiresOnce()
    {
        int fired = 0;
        // 窗口/间距 ≈ 200/15 ≈ 13×（时序测试口径 ≥10×）：任一间距被调度拉长到 >窗口才可能
        // 把突发切成两段；fire 等待用条件轮询 + 慷慨上限，防池线程饥饿把回调压过固定等待界
        // 造成偶发红（真实时序测试的固有余量，勿改回固定 Task.Delay 后即断言）。
        using var d = new BoundaryDebouncer(TimeSpan.FromMilliseconds(200), () => Interlocked.Increment(ref fired));
        for (int i = 0; i < 5; i++)
        {
            d.Trigger();
            await Task.Delay(15);
        }
        long deadline = Environment.TickCount64 + 5000;
        while (fired == 0 && Environment.TickCount64 < deadline)
            await Task.Delay(10);
        Assert.Equal(1, fired);
        // 稳定观察：远超窗口后仍只有一次 fire（验证 5 次触发合并为一次，而非逐个发出）
        await Task.Delay(500);
        Assert.Equal(1, fired);
    }

    [Fact]
    public async Task SeparateBursts_FireTwice()
    {
        int fired = 0;
        using var d = new BoundaryDebouncer(TimeSpan.FromMilliseconds(50), () => Interlocked.Increment(ref fired));
        d.Trigger();
        await Task.Delay(300);
        d.Trigger();
        await Task.Delay(300);
        Assert.Equal(2, fired);
    }

    [Fact]
    public void SmtcHeuristics_TitleChangeNeedsKnownPrevious()
    {
        Assert.False(SmtcHeuristics.IsTitleChange("", "A"));     // 首个标题只做基线
        Assert.False(SmtcHeuristics.IsTitleChange("A", "A"));
        Assert.True(SmtcHeuristics.IsTitleChange("A", "B"));
    }

    [Fact]
    public void SmtcHeuristics_PositionJumpBack_RequiresMeaningfulLastPosition()
    {
        Assert.False(SmtcHeuristics.IsPositionJumpBack(TimeSpan.Zero, TimeSpan.Zero));
        Assert.False(SmtcHeuristics.IsPositionJumpBack(TimeSpan.FromSeconds(3), TimeSpan.Zero));
        Assert.True(SmtcHeuristics.IsPositionJumpBack(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(5)));

        // 边界/反例钉死（口径：基线 ≥5s、回跳严格 >5s，恰好 5s 不算）
        Assert.False(SmtcHeuristics.IsPositionJumpBack(TimeSpan.FromSeconds(5), TimeSpan.Zero));                    // 恰好 5.000s 基线 + 恰好回跳 5.000s：不算
        Assert.False(SmtcHeuristics.IsPositionJumpBack(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5)));         // 恰好回跳 5.000s：不算
        Assert.True(SmtcHeuristics.IsPositionJumpBack(TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(4999)));  // 回跳 5.001s（刚过门槛）：算
        Assert.False(SmtcHeuristics.IsPositionJumpBack(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(70)));        // 反例：位置前进（前跳）不算
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --filter BoundaryDebouncerTests`
Expected: 编译失败，`BoundaryDebouncer` / `SmtcHeuristics` 未找到

- [ ] **Step 3: 实现**

创建 `src/Agc/Audio/BoundaryDebouncer.cs`：

```csharp
namespace Agc.Audio;

/// 触发合并：Trigger() 重置窗口；窗口内无新触发才真正发出一次回调。
/// SMTC 换项常伴随多个元数据事件（标题/时间轴/播放状态），合并为一次段边界。
/// 线程契约：Trigger() 任意线程可调（SMTC 事件线程），回调跑在线程池上，两者天然并发。
/// 满窗判定用 TickCount64 时间戳余量法（尾沿防抖）：回调醒来距最近一次触发未满窗口就按
/// 剩余时间重排、不发出，满窗才 _fire()——「吞触发」（取消并发 Trigger 刚重排的窗口）与
/// 「多发」两个竞态方向都关闭；残余的「触发恰落在发出时刻」顶多多发一次，代价有界
///（设计 §6：SMTC 误报 = 一次多余活跃期归位，无持续副作用）。
/// Dispose 契约：Dispose 后不得再调用 Trigger()（Timer.Change 会抛回给调用方）；
/// 在途回调可能晚于 Dispose 执行（Timer.Dispose 不排干已排队回调），重排路径有 ODE 兜底。
public sealed class BoundaryDebouncer : IDisposable
{
    private readonly TimeSpan _window;
    private readonly Action _fire;
    private readonly System.Threading.Timer _timer;
    private long _lastTriggerMs;    // 最近一次 Trigger 的 Environment.TickCount64（满窗判定基准）

    public BoundaryDebouncer(TimeSpan window, Action fire)
    {
        _window = window;
        _fire = fire;
        _timer = new System.Threading.Timer(_ => OnWindowElapsed(), null,
            Timeout.Infinite, Timeout.Infinite);
    }

    public void Trigger()
    {
        Interlocked.Exchange(ref _lastTriggerMs, Environment.TickCount64);
        _timer.Change(_window, Timeout.InfiniteTimeSpan);
    }

    private void OnWindowElapsed()
    {
        // 距最近一次触发未满窗口 = 回调排队期间又有新触发（窗口已被重置）：按剩余时间重排、
        // 本次不发出。此处绝不允许 Change(Infinite) 取消定时器——旧实现会把并发 Trigger 刚
        // 重排的窗口一并取消，孤立触发被整体吞掉（池线程排队延迟即拉宽竞态窗口，SMTC 元数据
        // 恰在系统忙碌时成簇到达）；任何 Trigger 都必须留下一次满窗评估。
        long remainMs = (long)_window.TotalMilliseconds
            - (Environment.TickCount64 - Interlocked.Read(ref _lastTriggerMs));
        if (remainMs > 0)
        {
            try { _timer.Change(TimeSpan.FromMilliseconds(remainMs), Timeout.InfiniteTimeSpan); }
            catch (ObjectDisposedException)
            {
                // Dispose 与在途回调并发：丢弃重排无语义损失（丢的只是关停期的尾沿）；
                // 异常绝不能逃出线程池回调——未处理异常会直接终止进程
            }
            return;
        }
        _fire();
    }

    public void Dispose() => _timer.Dispose();
}

/// SMTC 媒体项变更的启发式判据（纯函数，可单测）：
/// a) 标题变化 = 换了视频/曲目；b) 时间轴大幅回跳 = 换项/跳转。
public static class SmtcHeuristics
{
    /// 时间轴 5s 门槛（基线/回跳两处共用此常量，勿再内联魔法值）：
    /// 基线口径「≥ 门槛」、回跳口径「> 门槛」（恰好 5s 不算），口径固定于此，
    /// 边界由 BoundaryDebouncerTests 的边界/反例行钉死。
    private static readonly TimeSpan JumpThreshold = TimeSpan.FromSeconds(5);

    public static bool IsTitleChange(string lastTitle, string newTitle)
        => lastTitle.Length > 0 && lastTitle != newTitle;

    /// 需已有 ≥5s 的时间轴位置，且回跳 >5s 才算（避免起播/首帧的 0 值抖动误报）
    public static bool IsPositionJumpBack(TimeSpan last, TimeSpan now)
        => last >= JumpThreshold && now + JumpThreshold < last;
}
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --filter BoundaryDebouncerTests`
Expected: PASS（4 个测试）

- [ ] **Step 5: 提交**

```bash
git add src/Agc/Audio/BoundaryDebouncer.cs tests/Agc.Tests/BoundaryDebouncerTests.cs
git commit -m "feat: BoundaryDebouncer 触发合并与 SMTC 启发式纯函数"
```

> 注（2026-09-22 质量审查回写）：上方代码块已含审查修复——尾沿防抖时间戳余量法（消灭吞触发/多发两侧竞态）、Dispose 与在途回调竞态防护（catch ODE + Dispose 后禁调 Trigger 契约）、5s 门槛常量化与判据边界/反例行、真实时序测试等待口径（窗口/间距 ≥10× + 条件轮询等 fire + 稳定观察段；Task 8+ 的时序测试沿用此口径）。

---

### Task 7: SmtcSegmentSource（②）与 TFM 升级

**Files:**
- Modify: `src/Agc/Agc.csproj:5`
- Modify: `tests/Agc.Tests/Agc.Tests.csproj:3`
- Create: `src/Agc/Audio/SmtcSegmentSource.cs`

- [ ] **Step 1: 升级 TFM 并验证既有代码可编译**

`src/Agc/Agc.csproj:5` 的 `<TargetFramework>net8.0-windows</TargetFramework>` 改为：

```xml
    <!-- windows10.0.19041.0：解锁 WinRT 投影（Windows.Media.Control / SMTC），需 .NET 8 SDK -->
    <TargetFramework>net8.0-windows10.0.19041.0</TargetFramework>
```

`tests/Agc.Tests/Agc.Tests.csproj:3` 的 `<TargetFramework>net8.0-windows</TargetFramework>` 同样改为：

```xml
    <TargetFramework>net8.0-windows10.0.19041.0</TargetFramework>
```

（测试工程必须同级或更高平台版本才能引用主工程。）

Run: `dotnet build AGC.sln`
Expected: Build succeeded（既有代码不受影响）

- [ ] **Step 2: 实现 SmtcSegmentSource**

创建 `src/Agc/Audio/SmtcSegmentSource.cs`：

```csharp
using Windows.Media.Control;
using Agc.Infrastructure;

namespace Agc.Audio;

/// ② SMTC 媒体项变更 → “新音频开始” 边界信号（覆盖无缝连播、多窗口起播）。
/// 判据（SmtcHeuristics，1s 防抖合并）：新会话出现 / 标题变化 / 时间轴大幅回跳。
/// WinRT 不可用时 Available=false：设置窗置灰开关，其余信号源照常（降级不报错）。
/// 已知误报代价：一次多余活跃期归位（~5s 后冻结），无持续副作用。
public sealed class SmtcSegmentSource : IDisposable
{
    private readonly IAgcLogger _log;
    private readonly BoundaryDebouncer _debouncer;
    // 两字典被三条并发事件路径（会话变更/元数据/时间轴）读写，成对共 _sync 一锁整体互斥：
    // Dictionary 并发写是结构性损坏（撕裂桶位、桶链成环挂死），不是丢更新类良性竞态——
    // 「媒体 App 边播边关」时 Remove 与迟到事件的再插入正好交错，catch 只吞异常修不了集合状态
    private readonly object _sync = new();
    private readonly Dictionary<GlobalSystemMediaTransportControlsSession, string> _titles = new();
    private readonly Dictionary<GlobalSystemMediaTransportControlsSession, TimeSpan> _positions = new();
    // Attach 过的会话留档：Dispose 时逐一退订（只清字典覆盖不到 Dispose 时仍存活的会话）
    private readonly List<GlobalSystemMediaTransportControlsSession> _attached = new();
    private GlobalSystemMediaTransportControlsSessionManager? _mgr;

    public event Action? BoundaryDetected;

    public bool Available { get; private set; }

    // 须在消息循环启动前构造（接线于 Application.Run 之前），勿移入 UI 事件：下方
    // GetAwaiter().GetResult() 同步阻塞，消息循环运行中的 STA 线程上等 WinRT 异步有封锁死锁风险
    public SmtcSegmentSource(IAgcLogger log)
    {
        _log = log;
        _debouncer = new BoundaryDebouncer(TimeSpan.FromSeconds(1), () => BoundaryDetected?.Invoke());
        try
        {
            _mgr = GlobalSystemMediaTransportControlsSessionManager.RequestAsync()
                .GetAwaiter().GetResult();
            _mgr.SessionsChanged += OnSessionsChanged;
            foreach (var s in _mgr.GetSessions()) Attach(s);
            Available = true;
            _log.Info("smtc: media session source started");
        }
        catch (Exception ex)
        {
            Available = false;
            _log.Warning("smtc: unavailable (" + ex.Message + "); media-change detection disabled");
        }
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender,
        SessionsChangedEventArgs args)
    {
        try
        {
            var live = sender.GetSessions().ToList();
            var liveSet = live.ToHashSet();
            lock (_sync)
            {
                foreach (var stale in _titles.Keys.Where(k => !liveSet.Contains(k)).ToList())
                {
                    _titles.Remove(stale);
                    _positions.Remove(stale);
                }
                foreach (var s in live)
                    if (!_titles.ContainsKey(s)) { Attach(s); _debouncer.Trigger(); }   // 新会话出现 = 新媒体源
            }
        }
        catch { /* 会话枚举竞态可忽略（吞异常但不修复集合状态，故增删在 _sync 锁内） */ }
    }

    // 已消失会话不主动退订（自用工具，泄漏面可忽略）；但 Dispose 时逐一退订 Attach 过的会话，
    // 否则存活会话的事件订阅会反向续命本对象、Dispose 后事件流继续 Trigger() 违反
    // BoundaryDebouncer「Dispose 后不得再调用 Trigger()」契约
    private void Attach(GlobalSystemMediaTransportControlsSession s)
    {
        lock (_sync)
        {
            _titles[s] = "";
            _positions[s] = TimeSpan.Zero;
            _attached.Add(s);
            s.MediaPropertiesChanged += OnMediaPropertiesChanged;
            s.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
        }
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession s,
        MediaPropertiesChangedEventArgs e) => _ = UpdateTitleAsync(s);

    private async Task UpdateTitleAsync(GlobalSystemMediaTransportControlsSession s)
    {
        try
        {
            var props = await s.TryGetMediaPropertiesAsync();
            string title = props.Title ?? "";
            lock (_sync)
            {
                // 会话可能在 await 期间被清理（键已删）：仅键仍在（存活）才判读/回写，
                // 否则会复活陈旧键（陈旧基线 + 泄漏，直到下次 SessionsChanged 才被修剪）
                if (_titles.TryGetValue(s, out var last))
                {
                    if (SmtcHeuristics.IsTitleChange(last, title))
                        _debouncer.Trigger();
                    _titles[s] = title;
                }
            }
        }
        catch { /* 元数据竞态可忽略（吞异常但不修复集合状态，故读改写在 _sync 锁内）；已知残余：
                   两次请求完成序不保可能后写陈旧标题，1s 防抖 + 设计 §6 误报代价封顶，留待真机留意 */ }
    }

    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession s,
        TimelinePropertiesChangedEventArgs e)
    {
        try
        {
            var now = s.GetTimelineProperties().Position;
            lock (_sync)
            {
                // 迟到的事件回调可能落在会话清理之后：仅键仍在（存活）才判读/回写，勿复活陈旧键
                if (_positions.TryGetValue(s, out var last))
                {
                    if (SmtcHeuristics.IsPositionJumpBack(last, now))
                        _debouncer.Trigger();
                    _positions[s] = now;
                }
            }
        }
        catch { /* 时间轴竞态可忽略（吞异常但不修复集合状态，故读改写在 _sync 锁内） */ }
    }

    public void Dispose()
    {
        if (_mgr != null) _mgr.SessionsChanged -= OnSessionsChanged;
        lock (_sync)
        {
            foreach (var s in _attached)
            {
                s.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                s.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
            }
            _attached.Clear();
        }
        _debouncer.Dispose();
    }
}
```

- [ ] **Step 3: 构建验证（薄壳无单测——判据已在 Task 6 测过，WinRT 事件接线靠 Task 10 真机验证）**

Run: `dotnet build AGC.sln`
Expected: Build succeeded

- [ ] **Step 4: 提交**

```bash
git add src/Agc/Agc.csproj tests/Agc.Tests/Agc.Tests.csproj src/Agc/Audio/SmtcSegmentSource.cs
git commit -m "feat: SMTC 媒体切换信号源（②）+ TFM 升级解锁 WinRT"
```

> 注（2026-09-22 质量审查回写）：上方代码块已含审查修复——两字典并发读写收进 `_sync` 单锁（`Dictionary` 结构性并发修改不可兜底，catch 只吞异常不修集合状态）、Attach 过的会话留档并在 Dispose 逐一退订（「Dispose 后不得再 Trigger」名实相符）、构造须在消息循环启动前的注释钉死（同步阻塞勿移入 UI 事件）、时间轴事件参数用短名 `TimelinePropertiesChangedEventArgs`（上方旧名 `GlobalSystemMediaTransportControlsSessionTimelinePropertiesChangedEventArgs` 编不过 CS0246，实名以 WinRT 投影为准）。另：Task 6 代码块中 SmtcHeuristics 门槛注释措辞（「双口径有意不对称」→「口径固定于此」）已同步；Task 10 Step 4 真机清单已补「播放中关闭媒体 App 再重开/连续快速切歌」用例（压 remove/re-insert 竞态与元数据乱序完成窗口）。元数据两次请求完成序不保的后写陈旧标题残余未修（1s 防抖 + 设计 §6 误报代价封顶），留待真机留意。

---

### Task 8: SessionSegmentSource（③）

**Files:**
- Create: `src/Agc/Audio/SessionSegmentSource.cs`
- Test: `tests/Agc.Tests/SessionActivityTrackerTests.cs`

- [ ] **Step 1: 写失败测试（活性差异纯逻辑）**

创建 `tests/Agc.Tests/SessionActivityTrackerTests.cs`：

```csharp
using Agc.Audio;
using Xunit;

namespace Agc.Tests;

public class SessionActivityTrackerTests
{
    private static KeyValuePair<string, bool> S(string id, bool active) => new(id, active);

    [Fact]
    public void FirstSnapshot_IsBaselineOnly()
    {
        var t = new SessionActivityTracker();
        Assert.False(t.Observe(new[] { S("a", true), S("b", true) }));
    }

    [Fact]
    public void NewActiveSession_TriggersBoundary()
    {
        var t = new SessionActivityTracker();
        t.Observe(new[] { S("a", true) });
        Assert.True(t.Observe(new[] { S("a", true), S("b", true) }));
    }

    [Fact]
    public void InactiveToActive_TriggersBoundary()
    {
        var t = new SessionActivityTracker();
        t.Observe(new[] { S("a", false) });
        Assert.True(t.Observe(new[] { S("a", true) }));
    }

    [Fact]
    public void ActiveToInactive_DoesNotTrigger()
    {
        var t = new SessionActivityTracker();
        t.Observe(new[] { S("a", true) });
        Assert.False(t.Observe(new[] { S("a", false) }));
    }

    [Fact]
    public void NewInactiveSession_DoesNotTrigger()
    {
        var t = new SessionActivityTracker();
        t.Observe(new[] { S("a", true) });
        Assert.False(t.Observe(new[] { S("a", true), S("b", false) }));
    }

    [Fact]
    public void RemovedThenReaddedActive_TriggersAgain()
    {
        var t = new SessionActivityTracker();
        t.Observe(new[] { S("a", true) });
        t.Observe(System.Linq.Enumerable.Empty<KeyValuePair<string, bool>>());
        Assert.True(t.Observe(new[] { S("a", true) }));   // 重新出现的 Active 视为新起播
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --filter SessionActivityTrackerTests`
Expected: 编译失败，`SessionActivityTracker` 未找到

- [ ] **Step 3: 实现 SessionActivityTracker 与 SessionSegmentSource**

创建 `src/Agc/Audio/SessionSegmentSource.cs`：

```csharp
using NAudio.CoreAudioApi.Interfaces;
using Agc.Infrastructure;

namespace Agc.Audio;

/// 会话活性差异纯逻辑：新出现的 Active 会话、或 Inactive→Active = 应用起播边界。
/// 首轮快照只建基线（AGC 启动时已在播放的声音不触发边界，由 gate 的 Listening 规则接管）。
public sealed class SessionActivityTracker
{
    private readonly Dictionary<string, bool> _known = new();   // 会话实例 ID → 是否 Active
    private bool _baselined;

    /// 报告本轮会话快照（id, active）；返回是否应触发边界。
    public bool Observe(IEnumerable<KeyValuePair<string, bool>> snapshot)
    {
        bool boundary = false;
        var seen = new HashSet<string>();
        foreach (var kv in snapshot)
        {
            seen.Add(kv.Key);
            if (_known.TryGetValue(kv.Key, out bool was))
            {
                if (kv.Value && !was) boundary = true;          // Inactive → Active：应用起播
            }
            else if (_baselined && kv.Value)
            {
                boundary = true;                                // 新出现的 Active 会话
            }
            _known[kv.Key] = kv.Value;
        }
        foreach (var stale in _known.Keys.Where(k => !seen.Contains(k)).ToList())
            _known.Remove(stale);
        if (!_baselined) { _baselined = true; return false; }
        return boundary;
    }
}

/// ③ WASAPI 会话起播 → “新音频开始” 边界信号。
/// 200ms 轮询 CABLE Input 渲染端点上的会话表（轮询而非 COM 事件回调：规避本项目已知的
/// 共享枚举器陈旧 COM 状态问题，200ms 延迟对 5s 段头窗口无感）。
/// 已知噪声：微信/系统提示音的会话也会激活（会话级无法分辨内容），介意可在设置中关闭本信号源。
public sealed class SessionSegmentSource : IDisposable
{
    private readonly DeviceManager _devices;
    private readonly IAgcLogger _log;
    private readonly SessionActivityTracker _tracker = new();
    private readonly object _lock = new();
    private readonly System.Threading.Timer _timer;
    private NAudio.CoreAudioApi.AudioSessionManager? _mgr;
    private bool _faulted;                              // 故障记忆：只在「正常→故障」转换记一条日志
    private volatile bool _disposed;

    public event Action? BoundaryDetected;

    public SessionSegmentSource(DeviceManager devices, IAgcLogger log, int pollMs = 200)
    {
        _devices = devices;
        _log = log;
        _devices.DevicesChanged += OnDevicesChanged;
        _timer = new System.Threading.Timer(_ => Poll(), null, pollMs, pollMs);
        _log.Info("session-watcher: started (" + pollMs + "ms poll on CABLE Input)");
    }

    /// 设备变更后丢弃缓存的会话管理器（陈旧 COM 句柄），下轮重建
    private void OnDevicesChanged() { lock (_lock) _mgr = null; }

    private void Poll()
    {
        bool boundary;
        lock (_lock)
        {
            try
            {
                _mgr ??= _devices.GetVirtualCableRenderDevice()?.AudioSessionManager;
                if (_mgr == null) return;                       // 声卡不在：跳过，心跳恢复后继续
                _mgr.RefreshSessions();
                var snapshot = new List<KeyValuePair<string, bool>>();
                var sessions = _mgr.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    var s = sessions[i];
                    snapshot.Add(new KeyValuePair<string, bool>(
                        s.GetSessionInstanceIdentifier,
                        s.State == AudioSessionState.AudioSessionStateActive));
                }
                boundary = _tracker.Observe(snapshot);
                _faulted = false;                           // 恢复正常：允许下次故障再记一条
            }
            catch (Exception ex)
            {
                _mgr = null;                                    // 陈旧 COM 句柄：丢弃缓存，下轮重建
                // 故障可观测性只记「正常→故障」状态转换一条，不每次 catch 都记：
                // COM 持续坏时 200ms 一条会刷爆日志，一条异常细节足够定位
                if (!_faulted)
                {
                    _faulted = true;
                    _log.Warning("session-watcher: session enumeration failed (" + ex.Message
                        + "); cached session manager discarded, rebuilding next poll");
                }
                return;
            }
        }
        // 派发前检查 _disposed：Timer.Dispose 不排干在途回调，Dispose 后不得再驱动下游
        //（同 SmtcSegmentSource 的关停契约）。
        // 订阅者回调异常也不得逃出线程池 Timer 回调（未处理异常会直接终止进程）：
        // 吞掉保进程存活，边界信号尽力而为，宁丢一次边界（同 BoundaryDebouncer）
        if (boundary && !_disposed)
        {
            try { BoundaryDetected?.Invoke(); }
            catch { /* 订阅者异常吞掉：宁丢一次边界，不把全进程陪葬 */ }
        }
    }

    public void Dispose()
    {
        _disposed = true;                           // 先立标志再停 Timer：在途回调见标志即不再派发
        _timer.Dispose();
        _devices.DevicesChanged -= OnDevicesChanged;
    }
}
```

- [ ] **Step 4: 运行测试确认通过（全量回归）**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj`
Expected: PASS（全部测试）

- [ ] **Step 5: 提交**

```bash
git add src/Agc/Audio/SessionSegmentSource.cs tests/Agc.Tests/SessionActivityTrackerTests.cs
git commit -m "feat: WASAPI 会话起播信号源（③，200ms 轮询 + 纯逻辑差异）"
```

---

### Task 9: 设置界面与程序接线

**Files:**
- Modify: `src/Agc/App/SettingsWindow.cs`
- Modify: `src/Agc/App/TrayApp.cs:24-28,66`
- Modify: `src/Agc/Program.cs`

- [ ] **Step 1: Program 组装**

`src/Agc/Program.cs` 中 `var limiter = new PeakLimiter();` 与 `var pipeline = ...` 一段（33-36 行）改为：

```csharp
        var smoother = new GainSmoother();
        var limiter = new PeakLimiter();
        var gate = new SegmentGate(new SegmentGateOptions
        {
            Enabled = config.SegmentModeEnabled,
            SilenceGapSec = config.SegmentSilenceGapSec,
            SilenceGateLufs = config.SegmentSilenceGateLufs,
            UseSmtc = config.SegmentUseSmtc,
            UseSessionEvents = config.SegmentUseSessionEvents,
        });
        var pipeline = new Pipeline(meter, controller, smoother, limiter, gate);
```

`var engine = new AudioEngine(devices, pipeline, logger);` 之后、`var tray = new TrayApp(...)` 之前插入：

```csharp
        // ②③ 边界信号源：任意线程回调 → gate pending（Tick 节拍消费）
        var smtcSource = new SmtcSegmentSource(logger);
        smtcSource.BoundaryDetected += () => pipeline.NotifySegmentBoundary(SegmentBoundarySource.Smtc);
        var sessionSource = new SessionSegmentSource(devices, logger);
        sessionSource.BoundaryDetected += () => pipeline.NotifySegmentBoundary(SegmentBoundarySource.AudioSession);
        Application.ApplicationExit += (_, _) => { sessionSource.Dispose(); smtcSource.Dispose(); };
```

`var tray = new TrayApp(...)` 一行（45 行）改为：

```csharp
        var tray = new TrayApp(config, ConfigStore.DefaultPath, devices, pipeline, engine,
            volumeBinding, logger, smtcSource, sessionSource);
```

- [ ] **Step 2: TrayApp 透传**

`src/Agc/App/TrayApp.cs`：字段区（15-18 行）后加两个字段，构造函数（24-28 行）改为接收并保存信号源：

```csharp
    private readonly SmtcSegmentSource _smtcSource;
    private readonly SessionSegmentSource _sessionSource;

    public TrayApp(AgcConfig config, string configPath, DeviceManager devices,
        Pipeline pipeline, AudioEngine engine, SystemVolumeBinding volumeBinding, IAgcLogger log,
        SmtcSegmentSource smtcSource, SessionSegmentSource sessionSource)
    {
        _config = config; _configPath = configPath; _devices = devices;
        _pipeline = pipeline; _engine = engine; _volumeBinding = volumeBinding; _log = log;
        _smtcSource = smtcSource; _sessionSource = sessionSource;
```

`ShowSettings()` 中（66 行）构造改为：

```csharp
            _settingsWindow = new SettingsWindow(_config, _configPath, _devices, _pipeline, _engine,
                _volumeBinding, this, _smtcSource, _sessionSource);
```

- [ ] **Step 3: SettingsWindow 设置区**

`src/Agc/App/SettingsWindow.cs` 修改：

（a）using 区已含 `Agc.Dsp`；字段区（21-28 行）追加：

```csharp
    private CheckBox _segmentCheck = null!;
    private Label _gapLabel = null!;
    private NumericUpDown _gapInput = null!;
    private Label _gateLabel = null!;
    private NumericUpDown _gateInput = null!;
    private CheckBox _smtcCheck = null!;
    private CheckBox _sessionCheck = null!;
    private readonly SmtcSegmentSource _smtcSource;
    private readonly SessionSegmentSource _sessionSource;
```

（b）构造函数签名（30-31 行）改为（gate 从 `pipeline.Gate` 取，不再单独传）：

```csharp
    public SettingsWindow(AgcConfig config, string configPath, DeviceManager devices,
        Pipeline pipeline, AudioEngine engine, SystemVolumeBinding volumeBinding, TrayApp tray,
        SmtcSegmentSource smtcSource, SessionSegmentSource sessionSource)
    {
        _config = config; _configPath = configPath; _devices = devices;
        _pipeline = pipeline; _engine = engine; _volumeBinding = volumeBinding; _tray = tray;
        _smtcSource = smtcSource; _sessionSource = sessionSource;
```

（c）`ClientSize = new Size(420, 380);` 改为 `ClientSize = new Size(420, 560);`

（d）三个复选框（85-90 行）之后、`// 保存/关闭` 之前插入分段设置区：

```csharp
        // —— 分段调音 ——
        _segmentCheck = new CheckBox
        {
            Text = "分段调音（每段音频开始时调一次，之后保持）",
            Checked = _config.SegmentModeEnabled, AutoSize = true
        };
        _segmentCheck.CheckedChanged += (_, _) => UpdateSegmentChildEnabled();
        layout.Controls.Add(_segmentCheck);

        _gapLabel = new Label { Text = "静音持续（秒）≥ N 视作新段（3-60）", AutoSize = true };
        _gapInput = new NumericUpDown
        {
            Minimum = 3, Maximum = 60, DecimalPlaces = 0,
            Value = (decimal)Math.Clamp(_config.SegmentSilenceGapSec, 3, 60), Width = 80
        };
        layout.Controls.Add(_gapLabel);
        layout.Controls.Add(_gapInput);

        _gateLabel = new Label { Text = "静音电平门限（LUFS，-80 ~ -40）", AutoSize = true };
        _gateInput = new NumericUpDown
        {
            Minimum = -80, Maximum = -40, DecimalPlaces = 0,
            Value = (decimal)Math.Clamp(_config.SegmentSilenceGateLufs, -80, -40), Width = 80
        };
        layout.Controls.Add(_gateLabel);
        layout.Controls.Add(_gateInput);

        _smtcCheck = new CheckBox
        {
            Text = "媒体切换检测（SMTC，覆盖无缝连播）",
            Checked = _config.SegmentUseSmtc, AutoSize = true
        };
        if (!_smtcSource.Available)
        {
            _smtcCheck.Enabled = false;
            _smtcCheck.Text += "（本机不可用）";
        }
        layout.Controls.Add(_smtcCheck);

        _sessionCheck = new CheckBox
        {
            Text = "应用起播检测（会话事件）",
            Checked = _config.SegmentUseSessionEvents, AutoSize = true
        };
        layout.Controls.Add(_sessionCheck);

        UpdateSegmentChildEnabled();
```

（e）`RefreshStatus()` 中状态串（114-116 行）改为（`clampHint` 行前插入段状态行）：

```csharp
        string seg = _pipeline.Gate.Enabled
            ? "    段状态：" + SegmentStateText(snap.SegmentState)
            : "    段状态：实时模式";
        _statusLabel.Text =
            $"状态：{state}    响度：{FormatLufs(snap.MomentaryLufs)} LUFS（短时 {FormatLufs(snap.ShortTermLufs)}）" +
            $"\n增益：{snap.GainDb:F1} dB    集成：{FormatLufs(snap.IntegratedLufs)} LUFS" + seg + clampHint;
```

并在类内追加两个私有方法：

```csharp
    private static string SegmentStateText(SegmentState s) => s switch
    {
        SegmentState.Listening => "监听中",
        SegmentState.Armed => "待起始",
        SegmentState.Active => "活跃期（调音中）",
        SegmentState.Frozen => "冻结（保持）",
        _ => s.ToString()
    };

    private void UpdateSegmentChildEnabled()
    {
        bool on = _segmentCheck.Checked;
        _gapLabel.Enabled = _gapInput.Enabled = on;
        _gateLabel.Enabled = _gateInput.Enabled = on;
        _smtcCheck.Enabled = on && _smtcSource.Available;
        _sessionCheck.Enabled = on;
    }
```

（f）`Save()`（131-140 行）在 `ConfigStore.Save(_configPath, _config);` 之前插入持久化 + 热生效：

```csharp
        _config.SegmentModeEnabled = _segmentCheck.Checked;
        _config.SegmentSilenceGapSec = (double)_gapInput.Value;
        _config.SegmentSilenceGateLufs = (double)_gateInput.Value;
        _config.SegmentUseSmtc = _smtcCheck.Checked;
        _config.SegmentUseSessionEvents = _sessionCheck.Checked;
        // 热生效：直写运行中的段状态机选项（下次边界判定即用新参数，无需重启）
        var opt = _pipeline.Gate.Options;
        opt.Enabled = _config.SegmentModeEnabled;
        opt.SilenceGapSec = _config.SegmentSilenceGapSec;
        opt.SilenceGateLufs = _config.SegmentSilenceGateLufs;
        opt.UseSmtc = _config.SegmentUseSmtc;
        opt.UseSessionEvents = _config.SegmentUseSessionEvents;
```

- [ ] **Step 4: 构建验证**

Run: `dotnet build AGC.sln`
Expected: Build succeeded

- [ ] **Step 5: 提交**

```bash
git add src/Agc/Program.cs src/Agc/App/TrayApp.cs src/Agc/App/SettingsWindow.cs
git commit -m "feat: 分段调音设置界面（开关/阈值/信号源独立开关，保存热生效）"
```

---

### Task 10: 文档、全量验证与真机检查

**Files:**
- Modify: `README.md`

- [ ] **Step 1: 更新 README**

`README.md`「使用」一节（12 行）追加一行：

```markdown
- **分段调音**（默认开启）：每段音频开始时调一次音量，之后保持不变，段内响度动态原样保留。设置中可关闭回到实时调节模式，可调静音阈值、单独关闭 SMTC/会话检测。
```

「常见问题」一节追加一条：

```markdown
- **换了新视频但音量没重新调**：分段调音靠静音间隙/媒体切换/应用起播判定“新音频”，无缝连播且播放器不支持 SMTC 时会漏判——到设置里调小“静音持续秒数”或保持 SMTC 检测开启。
```

- [ ] **Step 2: 全量测试**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj`
Expected: PASS（全部测试）

- [ ] **Step 3: 发布构建冒烟**

Run: `dotnet publish src/Agc/Agc.csproj -c Release -r win-x64 /p:PublishSingleFile=true --self-contained`
Expected: 发布成功（含 WinRT 投影不缺依赖）

- [ ] **Step 4: 真机验证清单（手工，对照设计 §7.2）**

1. B 站连续点播（有间隙切换）→ 每段只调一次，段内安静/激烈起伏不再抽吸；
2. YouTube 自动连播（无缝）→ 验证 SMTC 是否补漏（段状态日志可见边界触发）；
3. 视频内长黑场转场 → 调大静音秒数后不误触发重调；
4. 双浏览器窗口交叠播放 → 行为可接受（平台限制：同浏览器窗口不可分）；
5. 冻结期拖系统音量/音量键 → 2s 内跟手，随后重新冻结；
6. 播放中来微信/系统通知 → 评估 ③ 的打扰程度，决定是否默认关闭；
7. 设置中关闭「分段调音」→ 与旧版实时模式 A/B 对比（应逐条一致）；
8. 设置保存后立即生效，无需重启。
9. 播放中直接关闭媒体 App 再重开、连续快速切歌 → 针对性压 SMTC 会话 remove/re-insert 竞态窗口与元数据乱序完成（Task 7 审查修复的残余暴露面），确认无漏报/误报累积。
10. 播放中切换默认输出设备、反复插拔声卡 → 观察会话枚举瞬时空表是否剪光基线、把在播会话全当「新起播」误触发一次（Task 8 审查 Minor 3 残余暴露面），有数据再决定是否加壳层毛刺过滤（上轮非空本轮空则跳过一轮）。

- [ ] **Step 5: 提交**

```bash
git add README.md
git commit -m "docs: 分段调音使用说明与排障"
```
