# AGC 用户音量与内容归一解耦实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把系统音量从 AGC 目标响度解耦为独立的输出增益，使滑块在任何内容上产生一致、即时的 dB 变化。

**Architecture:** AGC 固定把内容归一到 `config.TargetLufs`（±15 dB 只约束内容归一）；系统音量百分比经新的 `UserVolumeCurve` 映射成输出增益，在响度测量之后、峰值限幅之前乘入。用户增益不参与 AGC 闭环，因此不受 ±15 dB 限幅、分段冻结或目标变化过渡影响。

**Tech Stack:** C# / .NET 8（`net8.0-windows10.0.19041.0`）、NAudio 2.2.1、WinForms、xUnit。

---

## 文件结构

- 新建 `src/Agc/Dsp/UserVolumeCurve.cs`：系统音量百分比 → 输出增益 dB（纯函数）。
- 新建 `tests/Agc.Tests/UserVolumeCurveTests.cs`：映射锚点/单调性/静音测试。
- 修改 `src/Agc/Dsp/Pipeline.cs`：用户输出增益平滑、处理顺序、`PipelineStats.OutputGainDb`。
- 修改 `src/Agc/Audio/SystemVolumeBinding.cs`：映射为输出增益并推给 Pipeline。
- 修改 `src/Agc/Program.cs`：绑定构造参数更新。
- 修改 `src/Agc/Dsp/GainController.cs`：删除目标变化快速跟随/冻结期解冻。
- 修改 `src/Agc/App/SettingsWindow.cs`、`src/Agc/App/TrayApp.cs`：显示输出增益、更新提示文案。
- 修改 `tests/Agc.Tests/PipelineTests.cs`、`GainControllerTests.cs`、`SystemVolumeBindingTests.cs`。
- 删除 `src/Agc/Dsp/TargetLoudnessMapper.cs`、`tests/Agc.Tests/TargetLoudnessMapperTests.cs`。
- 修改 `README.md`、`docs/README.md`、`docs/superpowers/specs/2026-09-22-agc-segment-mode-design.md`。

---

### Task 1: 新增 `UserVolumeCurve` 音量映射

**Files:**
- Create: `src/Agc/Dsp/UserVolumeCurve.cs`
- Create: `tests/Agc.Tests/UserVolumeCurveTests.cs`

- [ ] **Step 1: 写失败测试**

创建 `tests/Agc.Tests/UserVolumeCurveTests.cs`：

```csharp
using Agc.Dsp;
using Xunit;

namespace Agc.Tests;

public class UserVolumeCurveTests
{
    [Theory]
    [InlineData(0, -14.0)]
    [InlineData(1, -13.72)]
    [InlineData(10, -11.2)]
    [InlineData(25, -7.0)]
    [InlineData(50, 0.0)]
    [InlineData(75, 4.0)]
    [InlineData(100, 8.0)]
    public void ToGainDb_Anchors(int percent, double expected)
    {
        Assert.Equal(expected, UserVolumeCurve.ToGainDb(percent), 6);
    }

    [Fact]
    public void ToGainDb_ClampsOutOfRange()
    {
        Assert.Equal(-14.0, UserVolumeCurve.ToGainDb(-5), 6);
        Assert.Equal(8.0, UserVolumeCurve.ToGainDb(150), 6);
    }

    [Fact]
    public void ToGainDb_IsMonotonic()
    {
        double prev = double.NegativeInfinity;
        for (int p = 0; p <= 100; p++)
        {
            double g = UserVolumeCurve.ToGainDb(p);
            Assert.True(g >= prev);
            prev = g;
        }
    }

    [Theory]
    [InlineData(-16, 50, -16)]
    [InlineData(-16, 100, -8)]
    [InlineData(-16, 10, -27.2)]
    [InlineData(-20, 50, -20)]
    public void ToNominalLufs_AddsBaseTarget(double baseLufs, int percent, double expected)
    {
        Assert.Equal(expected, UserVolumeCurve.ToNominalLufs(percent, baseLufs), 6);
    }

    [Fact]
    public void ZeroPercent_IsMute()
    {
        Assert.True(UserVolumeCurve.IsMute(0));
        Assert.False(UserVolumeCurve.IsMute(1));
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --nologo --filter "FullyQualifiedName~UserVolumeCurveTests"`

Expected: 编译失败，`CS0103: The name 'UserVolumeCurve' does not exist`（类尚未实现）。

- [ ] **Step 3: 实现映射类**

创建 `src/Agc/Dsp/UserVolumeCurve.cs`：

```csharp
namespace Agc.Dsp;

/// 系统音量百分比 ↔ 独立输出增益（相对 50% 基准，dB）。
/// 保留旧刻度：0% 静音；1-50% → -14..0 dB；50-100% → 0..+8 dB。
/// 该增益在 AGC 归一之后、限幅之前叠加，不占用 AGC 的 ±15 dB 内容归一余量。
public static class UserVolumeCurve
{
    public static bool IsMute(int percent) => percent <= 0;

    /// 返回相对 50% 的输出增益（dB）。0% 返回 -14（实际由静音态控制）。
    public static double ToGainDb(int percent)
    {
        double p = Math.Clamp(percent, 0, 100);
        return p <= 50 ? -14.0 + (p / 50.0) * 14.0 : ((p - 50.0) / 50.0) * 8.0;
    }

    /// 名义绝对响度（仅展示）：基准归一目标 + 输出增益。
    public static double ToNominalLufs(int percent, double baseLufs) => baseLufs + ToGainDb(percent);
}
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --nologo --filter "FullyQualifiedName~UserVolumeCurveTests"`

Expected: PASS，`Failed: 0`。

- [ ] **Step 5: 提交**

```powershell
git add src/Agc/Dsp/UserVolumeCurve.cs tests/Agc.Tests/UserVolumeCurveTests.cs
git commit -m "feat: add user volume to output gain curve"
```

---

### Task 2: Pipeline 增加独立输出增益

**Files:**
- Modify: `src/Agc/Dsp/Pipeline.cs`
- Test: `tests/Agc.Tests/PipelineTests.cs`

- [ ] **Step 1: 写失败测试**

在 `tests/Agc.Tests/PipelineTests.cs` 中：

1. 用下面两个测试替换原有的 `Bypass_PassesSamplesThroughUnchanged` 方法（原方法假设旁路完全直通，现改为仍有限幅器与用户增益）：

```csharp
    [Fact]
    public void Bypass_SkipsAgcGain_ButLimiterStillProcesses()
    {
        var pipe = New();
        pipe.Enabled = false;
        var input = TestAudio.Sine(1000, Fs, 0.5, 1.0);
        var left = (float[])input.Clone();
        var right = (float[])input.Clone();
        pipe.Process(new[] { left, right }, input.Length);
        // PeakLimiter 的 lookahead 缓冲延迟 N-1 = 479 帧（N=480）；0.5 幅度未触发限幅
        Assert.Equal(input[2000 - 479], left[2000], 4);
    }

    [Fact]
    public void Bypass_StillAppliesOutputGain()
    {
        var pipe = New();
        pipe.Enabled = false;
        pipe.SetOutputGainDb(-6.0);
        var input = TestAudio.Sine(1000, Fs, 0.5, 2.0);
        var left = (float[])input.Clone();
        var right = (float[])input.Clone();
        pipe.Process(new[] { left, right }, input.Length);
        int start = input.Length - Fs / 2;
        double ratio = Rms(left, start, Fs / 2) / Rms(input, start, Fs / 2);
        Assert.Equal(Math.Pow(10, -6.0 / 20), ratio, 2);
    }
```

2. 在 `PipelineTests` 中（例如 `Muted_OutputsSilence` 之前）追加以下测试：

```csharp
    [Fact]
    public void OutputVolume_ScalesOutput_ButAgcMeterAndGainStayUnchanged()
    {
        var pipe = New();
        var input = TestAudio.Sine(1000, Fs, 0.1, 2.0);
        var l1 = (float[])input.Clone();
        var r1 = (float[])input.Clone();
        pipe.Process(new[] { l1, r1 }, input.Length);
        var before = pipe.Snapshot();

        pipe.SetOutputGainDb(-6.0);
        var l2 = (float[])input.Clone();
        var r2 = (float[])input.Clone();
        pipe.Process(new[] { l2, r2 }, input.Length);
        var after = pipe.Snapshot();

        Assert.Equal(before.MomentaryLufs, after.MomentaryLufs, 1);
        Assert.Equal(0.0, after.GainDb, 3);
        Assert.Equal(-6.0, after.OutputGainDb, 1);
        int start = input.Length - Fs / 2;
        double ratio = Rms(l2, start, Fs / 2) / Rms(l1, start, Fs / 2);
        Assert.Equal(Math.Pow(10, -6.0 / 20), ratio, 2);
    }

    [Fact]
    public void OutputVolumeBoost_IsCaughtByLimiter()
    {
        var pipe = New();
        pipe.SetOutputGainDb(8.0);
        var input = TestAudio.Sine(1000, Fs, 0.8, 1.0);
        var left = (float[])input.Clone();
        var right = (float[])input.Clone();
        pipe.Process(new[] { left, right }, input.Length);
        float peak = 0;
        for (int i = input.Length / 2; i < input.Length; i++)
            peak = Math.Max(peak, Math.Abs(left[i]));
        // 限幅阈值 -1 dBFS ≈ 0.891；若用户增益在限幅器之后，峰值会是 ~2.0
        Assert.InRange(peak, 0.5f, 0.92f);
    }

    [Fact]
    public void OutputVolume_StillApplies_WhenAgcGainAtRail()
    {
        var meter = new LoudnessMeter(new KWeighting());
        var controller = new GainController(new GainControllerOptions
        {
            TargetLufs = -16,
            PreheatDurationSec = 0,
            SlowRateDbPerSec = 1000,
            MidRateDbPerSec = 1000,
            MidReleaseRateDbPerSec = 1000,
        });
        var pipe = new Pipeline(meter, controller, new GainSmoother(Fs), new PeakLimiter(Fs),
            new SegmentGate(new SegmentGateOptions { Enabled = false }));

        PumpTone(pipe, 0.9, 3.0);
        var before = pipe.Snapshot();
        Assert.InRange(before.GainDb, -15.01, -14.5);

        pipe.SetOutputGainDb(-6.0);
        PumpTone(pipe, 0.9, 1.0);
        var after = pipe.Snapshot();
        Assert.InRange(after.GainDb, -15.01, -14.5);      // AGC 仍钉在 -15 轨
        Assert.Equal(-6.0, after.OutputGainDb, 1);        // 用户增益独立生效
    }
```

3. 在 `PipelineTests` 类末尾追加两个私有辅助方法（放在 `PumpSound` 之后即可）：

```csharp
    private static double Rms(float[] x, int start, int count)
    {
        double sum = 0;
        for (int i = start; i < start + count; i++) sum += x[i] * (double)x[i];
        return Math.Sqrt(sum / count);
    }

    private static void PumpTone(Pipeline pipe, double amplitude, double seconds)
    {
        int frames = Fs / 10;
        int n = (int)Math.Round(seconds * 10);
        for (int i = 0; i < n; i++)
        {
            var l = new float[frames];
            var r = new float[frames];
            for (int s = 0; s < frames; s++)
            {
                float v = (float)(amplitude * Math.Sin(2 * Math.PI * 1000 * (i * frames + s) / Fs));
                l[s] = v;
                r[s] = v;
            }
            pipe.Process(new[] { l, r }, frames);
            pipe.Tick();
        }
    }
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --nologo --filter "FullyQualifiedName~PipelineTests"`

Expected: 编译失败：`'Pipeline' does not contain a definition for 'SetOutputGainDb'`，以及 `PipelineStats` 没有 `OutputGainDb`。

- [ ] **Step 3: 实现 Pipeline 输出增益**

修改 `src/Agc/Dsp/Pipeline.cs`：

1. 结构体增加字段：

```csharp
public struct PipelineStats
{
    public double MomentaryLufs, ShortTermLufs, IntegratedLufs, GainDb, TargetDb, OutputGainDb;
    public bool Enabled, AtPositiveClamp, IsSilent, Muted;
    public SegmentState SegmentState;
}
```

2. 类字段区增加（放在 `_tickPeriod` 之后）：

```csharp
    private readonly GainSmoother _volumeSmoother = new();   // 用户输出增益平滑（固定 48k）
    private const double VolumeRampDbPerSec = 200.0;         // 14 dB ≈ 70 ms，避免滑块步进咔哒
```

并在共享状态字段区增加：

```csharp
    private double _outputGainDb;
```

3. 在 `SetTargetLufs` 之后增加：

```csharp
    /// 系统音量映射后的独立输出增益（dB，AGC 之后、限幅之前）。不参与 AGC 闭环。
    public void SetOutputGainDb(double db) => Volatile.Write(ref _outputGainDb, Math.Clamp(db, -60.0, 12.0));
```

4. 用以下实现替换整个 `Process` 方法：

```csharp
    public void Process(float[][] channels, int frameCount)
    {
        if (Volatile.Read(ref _muted))
        {
            // 静音：输出全零（仍写环 → 渲染端拿到静音），不测响度、不动增益
            for (int c = 0; c < channels.Length; c++)
                Array.Clear(channels[c], 0, frameCount);
            return;
        }

        double volumeDb = Volatile.Read(ref _outputGainDb);

        if (!Volatile.Read(ref _enabled))
        {
            _smoother.Reset();     // 旁路：AGC 不施加增益；用户音量与峰值保护仍生效
            _volumeSmoother.Apply(channels, frameCount, volumeDb, VolumeRampDbPerSec);
            _limiter.Process(channels, frameCount);
            return;
        }

        _smoother.Apply(channels, frameCount, Volatile.Read(ref _targetDb), Volatile.Read(ref _maxRateDbPerSec));
        _meter.Process(channels, frameCount);   // 闭环：测量点在用户音量之前
        _volumeSmoother.Apply(channels, frameCount, volumeDb, VolumeRampDbPerSec);
        _limiter.Process(channels, frameCount); // 最后限幅（在用户音量之后）
        Volatile.Write(ref _snapGain, _smoother.CurrentGainDb);
        Volatile.Write(ref _snapTarget, Volatile.Read(ref _targetDb));
        Volatile.Write(ref _snapMomentary, _meter.MomentaryLUFS);
        Volatile.Write(ref _snapShort, _meter.ShortTermLUFS);
        Volatile.Write(ref _snapIntegrated, _meter.IntegratedLUFS);
        Volatile.Write(ref _snapClamp, _controller.AtPositiveClamp);
        Volatile.Write(ref _snapSilent, _meter.IsSilentBlock);
    }
```

5. `Snapshot()` 中增加 `OutputGainDb` 赋值（放在 `TargetDb` 之后）：

```csharp
        OutputGainDb = _volumeSmoother.CurrentGainDb,
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --nologo --filter "FullyQualifiedName~PipelineTests"`

Expected: PASS，`Failed: 0`。

- [ ] **Step 5: 提交**

```powershell
git add src/Agc/Dsp/Pipeline.cs tests/Agc.Tests/PipelineTests.cs
git commit -m "feat: apply user volume as independent output gain"
```

---

### Task 3: SystemVolumeBinding 改为输出增益，并更新装配

**Files:**
- Modify: `src/Agc/Audio/SystemVolumeBinding.cs`
- Modify: `src/Agc/Program.cs`
- Test: `tests/Agc.Tests/SystemVolumeBindingTests.cs`

- [ ] **Step 1: 写失败测试**

用以下内容整体替换 `tests/Agc.Tests/SystemVolumeBindingTests.cs`：

```csharp
using Agc.Audio;
using Xunit;

namespace Agc.Tests;

public class SystemVolumeBindingTests
{
    [Fact]
    public void NaNPercent_FallsBackToUnityGain()
    {
        var (gainDb, mute) = SystemVolumeBinding.MapState(double.NaN, muted: false);
        Assert.Equal(0.0, gainDb, 6);
        Assert.False(mute);
    }

    [Fact]
    public void FiftyPercent_IsUnityGain()
    {
        var (gainDb, mute) = SystemVolumeBinding.MapState(50, muted: false);
        Assert.Equal(0.0, gainDb, 6);
        Assert.False(mute);
    }

    [Fact]
    public void HundredPercent_IsPlusEightDb()
    {
        var (gainDb, mute) = SystemVolumeBinding.MapState(100, muted: false);
        Assert.Equal(8.0, gainDb, 6);
        Assert.False(mute);
    }

    [Fact]
    public void ZeroPercent_MapsToMute()
    {
        var (gainDb, mute) = SystemVolumeBinding.MapState(0, muted: false);
        Assert.True(mute);
        Assert.Equal(-14.0, gainDb, 6);
    }

    [Fact]
    public void FractionZeroishPercent_StillMutes()
    {
        var (_, mute) = SystemVolumeBinding.MapState(0.4, muted: false);
        Assert.True(mute);
    }

    [Fact]
    public void SystemMute_ForcesMuteEvenAtFullVolume()
    {
        var (_, mute) = SystemVolumeBinding.MapState(100, muted: true);
        Assert.True(mute);
    }

    [Fact]
    public void OnePercent_MapsToMinus13Point72Db()
    {
        var (gainDb, mute) = SystemVolumeBinding.MapState(1, muted: false);
        Assert.False(mute);
        Assert.Equal(-13.72, gainDb, 6);
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --nologo --filter "FullyQualifiedName~SystemVolumeBindingTests"`

Expected: 编译失败：`MapState` 不接受 2 个参数（旧实现仍需要 `fallbackLufs`）。

- [ ] **Step 3: 实现绑定与装配**

修改 `src/Agc/Audio/SystemVolumeBinding.cs`：

1. 类摘要的第一行替换为（保留其后的“以 500ms 轮询读取……”与 COM 生命周期注释）：

```csharp
/// 监听系统默认播放设备（VB-Cable）端点音量 → 独立输出增益（0-100% 分段线性）与静音。
/// 端点音量不衰减 AGC 的采集输入（实机探针 0.0 dB），因此把它反馈为 Pipeline 的输出增益
/// （AGC 归一之后、限幅之前），不参与 AGC 目标与 ±15 dB 限幅。
```

2. 字段区删除 `_fallbackLufs`、`_lastPushedLufs`，并改为：

```csharp
    private readonly DeviceManager _devices;
    private readonly Pipeline _pipeline;
    private readonly IAgcLogger _log;
    private readonly object _lock = new();
    private MMDevice? _device;
    private AudioEndpointVolume? _endpoint;
    private readonly List<MMDevice> _retired = new();
    private bool _running;
    private System.Threading.Timer? _poll;
    private volatile int _currentPercent = -1;
    private volatile bool _currentMuted;
    private double _currentGainDb;
    private double _lastPushedGainDb = double.NaN;
    private bool _lastPushedMute;
    private bool _hasGoodState;
    private long _lastWarnTicks;
    private long _lastRebindTicks;
```

3. 构造函数替换为：

```csharp
    public SystemVolumeBinding(DeviceManager devices, Pipeline pipeline, IAgcLogger log)
    {
        _devices = devices;
        _pipeline = pipeline;
        _log = log;
        _devices.DevicesChanged += () => { if (_running) Reload(); };
    }
```

4. 属性与 `MapState` 替换为：

```csharp
    /// 最近一次推送到 pipeline 的音量百分比；-1 表示端点无音量（NaN 回退）
    public int CurrentPercent => _currentPercent;
    public bool CurrentMuted => _currentMuted;
    /// 最近一次推送到 pipeline 的输出增益（dB）；无端点时为 0
    public double CurrentGainDb => Volatile.Read(ref _currentGainDb);

    /// 系统音量百分比 + 静音态 → (输出增益 dB, 是否静音)。NaN → 0 dB 回退。
    public static (double GainDb, bool Mute) MapState(double percent, bool muted)
    {
        if (double.IsNaN(percent)) return (0.0, false);
        int p = (int)Math.Round(Math.Clamp(percent, 0, 100));
        if (muted || UserVolumeCurve.IsMute(p)) return (UserVolumeCurve.ToGainDb(0), true);
        return (UserVolumeCurve.ToGainDb(p), false);
    }
```

5. `Push()` 中失败兜底块替换为：

```csharp
        if (failed)
        {
            // 读取瞬时失败/无端点：保持上次输出增益不动，避免输出在回退值间来回跳；
            // 从未获得过好值时才用 0 dB 兜底（即 AGC 目标响度）。
            if (!_hasGoodState)
            {
                var fb = MapState(double.NaN, false);
                _lastPushedGainDb = fb.GainDb;
                _lastPushedMute = fb.Mute;
                _log.Info($"volume binding: no endpoint read yet → output {fb.GainDb:F1} dB (fallback)");
                _pipeline.SetOutputGainDb(fb.GainDb);
                _pipeline.SetMute(fb.Mute);
                Volatile.Write(ref _currentGainDb, fb.GainDb);
            }
            return;
        }
```

6. `Push()` 成功路径的后半段替换为：

```csharp
        _hasGoodState = true;
        var (gainDb, mute) = MapState(percent, systemMuted);
        if (gainDb != _lastPushedGainDb || mute != _lastPushedMute)
        {
            _lastPushedGainDb = gainDb;
            _lastPushedMute = mute;
            _log.Info($"volume binding: {percent:F0}% (mute={systemMuted}) → output {gainDb:F1} dB, mute={mute}");
        }
        _pipeline.SetOutputGainDb(gainDb);
        _pipeline.SetMute(mute);
        _currentPercent = double.IsNaN(percent) ? -1 : (int)Math.Round(Math.Clamp(percent, 0, 100));
        _currentMuted = mute;
        Volatile.Write(ref _currentGainDb, gainDb);
```

7. 修改 `src/Agc/Program.cs` 第 54-55 行：

```csharp
        // 系统音量 → 独立输出增益（不再改 AGC 目标；AGC 固定归一内容）
        var volumeBinding = new SystemVolumeBinding(devices, pipeline, logger);
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --nologo --filter "FullyQualifiedName~SystemVolumeBindingTests"`

Expected: PASS，`Failed: 0`。

- [ ] **Step 5: 提交**

```powershell
git add src/Agc/Audio/SystemVolumeBinding.cs src/Agc/Program.cs tests/Agc.Tests/SystemVolumeBindingTests.cs
git commit -m "feat: bind system volume to output gain"
```

---

### Task 4: 删除 GainController 的目标变化快速跟随

**Files:**
- Modify: `src/Agc/Dsp/GainController.cs`
- Test: `tests/Agc.Tests/GainControllerTests.cs`

- [ ] **Step 1: 写失败测试**

在 `tests/Agc.Tests/GainControllerTests.cs` 中：

1. 删除 `UserTargetChange_FollowsQuickly` 和 `FrozenHold_LiftsDuringUserTargetChange_ThenRefreezes` 两个测试方法。
2. 在 `FrozenHold_LocksTargetAtActualGain` 之后追加：

```csharp
    [Fact]
    public void FrozenHold_StaysFrozen_AfterTargetChange()
    {
        var c = New();
        var (t1, r1) = c.Update(-16, -16, -16, 5.0, 100.0, frozenHold: true);
        Assert.Equal(5.0, t1, 3);
        Assert.Equal(0.0, r1, 3);

        c.SetTargetLufs(-20);
        var (t2, r2) = c.Update(-16, -16, -16, 5.0, 100.1, frozenHold: true);
        Assert.Equal(5.0, t2, 3);
        Assert.Equal(0.0, r2, 3);
    }
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --nologo --filter "FullyQualifiedName~GainControllerTests"`

Expected: `FrozenHold_StaysFrozen_AfterTargetChange` 失败，实际 `r2` 为 `8.0` 而不是 `0.0`（旧实现解冻）。

- [ ] **Step 3: 删除快速跟随逻辑**

修改 `src/Agc/Dsp/GainController.cs`：

1. 删除字段：

```csharp
    private double _lastTargetLufs;
    private double _transitionUntil = -1;
```

以及常量：

```csharp
    private const double TransitionSec = 5.0;
    private const double TransitionRateDbPerSec = 8.0;
```

2. 构造函数中删除：

```csharp
        _lastTargetLufs = options.TargetLufs;
```

3. `Reset()` 中删除：

```csharp
        _transitionUntil = -1;
        _lastTargetLufs = _o.TargetLufs;
```

4. `Update()` 开头中，将这段（从“用户目标变化”注释到冻结判断）：

```csharp
        // 用户目标变化（拖动系统音量滑块 → SetTargetLufs 每次新值）：开一个快速跟随窗口。
        // 实机证实 VB-Cable 端点音量对输入信号无衰减（探针差 0.0 dB），滑块唯一作用通道是
        // 目标映射；若跟随速率仍被非对称 1 dB/s 释放限死，用户拖动就"没有区别"。
        if (_o.TargetLufs != _lastTargetLufs)
        {
            _lastTargetLufs = _o.TargetLufs;
            _transitionUntil = elapsedSeconds + TransitionSec;
        }

        // 分段模式冻结期：目标锁死在当前实际增益、速率 0（内容响度波动不驱动增益）。
        // 唯一例外：用户目标变化（拖系统音量）后的快速跟随窗口内照常调整——用户指令必须
        // 跟手；窗口到期自动重新冻结。
        if (frozenHold && elapsedSeconds >= _transitionUntil)
            return (current, 0.0);
```

替换为：

```csharp
        // 分段模式冻结期：目标锁死在当前实际增益、速率 0（内容响度波动不驱动增益）。
        if (frozenHold)
            return (current, 0.0);
```

5. 中速层判断中，将：

```csharp
        // 用户拖音量（目标变化窗口内）不检查容差：误差是人为知情的（目标刚变），全程用快速率，
        // 不然会剩最后 ±3 LU 落入慢层爬行（0.3 dB/s），用户感知"拖了没反应"。
        bool inTransition = elapsedSeconds < _transitionUntil;
        if (double.IsFinite(shortTermLufs) &&
            (inTransition || Math.Abs(_o.TargetLufs - shortTermLufs) > _o.MidToleranceLu))
        {
            diff = _o.TargetLufs - shortTermLufs;
            rate = MidRate(diff);
            if (inTransition) rate = Math.Max(rate, TransitionRateDbPerSec);
        }
```

替换为：

```csharp
        if (double.IsFinite(shortTermLufs) &&
            Math.Abs(_o.TargetLufs - shortTermLufs) > _o.MidToleranceLu)
        {
            diff = _o.TargetLufs - shortTermLufs;
            rate = MidRate(diff);
        }
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --nologo --filter "FullyQualifiedName~GainControllerTests"`

Expected: PASS，`Failed: 0`。

- [ ] **Step 5: 提交**

```powershell
git add src/Agc/Dsp/GainController.cs tests/Agc.Tests/GainControllerTests.cs
git commit -m "refactor: remove volume-driven target fast follow"
```

---

### Task 5: 设置界面与托盘提示改为输出增益

**Files:**
- Modify: `src/Agc/App/SettingsWindow.cs`
- Modify: `src/Agc/App/TrayApp.cs`

- [ ] **Step 1: 修改设置窗口文案与状态**

修改 `src/Agc/App/SettingsWindow.cs`：

1. 音量区标题与注释（第 56-57 行）改为：

```csharp
        // 系统音量：独立输出增益（任务栏/音量键调节）
        layout.Controls.Add(new Label { Text = "系统音量（输出增益）" });
```

2. 低音量提示复选框（第 97 行）改为：

```csharp
        _lowNotifyCheck = new CheckBox { Text = "内容过轻提示（AGC 增益上限）", Checked = _config.LowVolumeNotify, AutoSize = true };
```

3. `RefreshStatus()` 中的静音与提示文案（第 165-178 行）替换为：

```csharp
        if (snap.Muted)
        {
            _statusLabel.Text = "状态：已静音（系统音量 0% 或端点静音，输出无声）";
            return;
        }
        string state = snap.Enabled ? "自动" : "已暂停";
        string clampHint = snap.AtPositiveClamp
            ? "\n提示：内容过轻，AGC 增益已达 +15 dB 上限；可提高系统音量（最多再 +8 dB）。" : "";
        string seg = _pipeline.Gate.Enabled
            ? "    段状态：" + SegmentStateText(snap.SegmentState)
            : "    段状态：实时模式";
        _statusLabel.Text =
            $"状态：{state}    AGC 响度：{FormatLufs(snap.MomentaryLufs)} LUFS（短时 {FormatLufs(snap.ShortTermLufs)}）" +
            $"\nAGC 增益：{snap.GainDb:F1} dB    输出增益：{snap.OutputGainDb:F1} dB    集成：{FormatLufs(snap.IntegratedLufs)} LUFS" + seg + clampHint;
```

4. `FormatVolume()` 替换为：

```csharp
    private string FormatVolume()
    {
        int p = _volumeBinding.CurrentPercent;
        string head = p < 0
            ? "无音量端点信息，输出增益 0 dB"
            : $"当前 {p}% · 输出增益 {_volumeBinding.CurrentGainDb:F1} dB（名义 {UserVolumeCurve.ToNominalLufs(p, _config.TargetLufs):F0} LUFS）";
        if (_volumeBinding.CurrentMuted) head += "（已静音）";
        return $"跟随系统音量 · {head}";
    }
```

- [ ] **Step 2: 修改托盘诊断与气泡**

修改 `src/Agc/App/TrayApp.cs`：

1. 诊断日志行（第 138-140 行）改为：

```csharp
            _log.Info($"diag: vol={_volumeBinding.CurrentPercent}% vgain={snap.OutputGainDb:F1} gainT={snap.TargetDb:F1} gain={snap.GainDb:F1} " +
                      $"in={input:F1} mom={snap.MomentaryLufs:F1} st={snap.ShortTermLufs:F1} int={snap.IntegratedLufs:F1}");
```

2. 气泡提示（第 145 行）改为：

```csharp
            _icon.ShowBalloonTip(5000, "AGC", "内容过轻：AGC 增益已达 +15 dB 上限；可提高系统音量（最多再 +8 dB）。", ToolTipIcon.Warning);
```

- [ ] **Step 3: 运行完整测试**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --nologo`

Expected: PASS，`Failed: 0`。

- [ ] **Step 4: 提交**

```powershell
git add src/Agc/App/SettingsWindow.cs src/Agc/App/TrayApp.cs
git commit -m "feat: show output gain in settings and diagnostics"
```

---

### Task 6: 删除旧映射、更新文档

**Files:**
- Delete: `src/Agc/Dsp/TargetLoudnessMapper.cs`
- Delete: `tests/Agc.Tests/TargetLoudnessMapperTests.cs`
- Modify: `README.md`
- Modify: `docs/superpowers/specs/2026-09-22-agc-segment-mode-design.md`
- Modify: `docs/README.md`

- [ ] **Step 1: 删除旧类与旧测试**

Run:

```powershell
git rm src/Agc/Dsp/TargetLoudnessMapper.cs tests/Agc.Tests/TargetLoudnessMapperTests.cs
```

- [ ] **Step 2: 更新根 README 的音量控制说明**

将 `README.md` 第 13 行替换为：

```markdown
- **音量控制**：跟随系统音量（任务栏/键盘音量键）。0% 静音、50% = 0 dB 基准、100% = +8 dB。系统音量是独立的输出增益，不参与 AGC 的内容归一（±15 dB），所以无论视频原始响度如何，拖动滑块都产生一致的音量变化。AGC 会把内容归一到配置目标（默认 -16 LUFS；此时 50% ≈ -16 LUFS、100% ≈ -8 LUFS）。极轻内容若 AGC 已达 +15 dB 上限，系统音量最多还能再提升 8 dB。
```

- [ ] **Step 3: 标注分段设计中的旧行为**

在 `docs/superpowers/specs/2026-09-22-agc-segment-mode-design.md` 的“状态”行后追加：

```markdown
- 后续变更：系统音量与目标响度解耦后（[2026-12-23 设计](2026-12-23-agc-user-volume-decoupling-design.md)），本文 §4「Frozen 期拖系统音量立即跟随」不再适用；用户音量现为独立输出增益，始终生效。
```

- [ ] **Step 4: 更新文档索引**

在 `docs/README.md` 的“文档清单”表格末尾追加：

```markdown
| `specs/2026-12-23-agc-user-volume-decoupling-design.md` | 设计 | 2026-12-23 | 已实施 | 系统音量与 AGC 目标解耦：独立输出增益 |
| `plans/2026-12-23-agc-user-volume-decoupling.md` | 计划 | 2026-12-23 | 已执行 | TDD 实施步骤 |
```

并将“当前代码结构”中这一行：

```markdown
    SystemVolumeBinding.cs 系统音量 → 目标响度映射与静默（COM 生命周期见类注释）
```

替换为：

```markdown
    SystemVolumeBinding.cs 系统音量 → 输出增益映射与静音（COM 生命周期见类注释）
```

- [ ] **Step 5: 运行完整测试**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --nologo`

Expected: PASS，`Failed: 0`。

- [ ] **Step 6: 提交**

```powershell
git add -A
git commit -m "docs: document user volume decoupling"
```

注意：只提交本任务涉及的文件；不要提交工作区里原有的未跟踪文件 `review_diff.txt`。若 `git add -A` 会带入它，改用显式的文件列表：

```powershell
git add README.md docs/README.md docs/superpowers/specs/2026-09-22-agc-segment-mode-design.md
git commit -m "docs: document user volume decoupling"
```

---

### Task 7: 全量验证

**Files:**
- 无代码改动

- [ ] **Step 1: 运行完整测试**

Run: `dotnet test tests/Agc.Tests/Agc.Tests.csproj --nologo`

Expected: 所有测试通过，`Failed: 0`。

- [ ] **Step 2: 构建发布配置**

Run: `dotnet build AGC.sln --nologo -c Release`

Expected: 构建成功（0 error）。

- [ ] **Step 3: 真机验证（需要重启正在运行的 Agc.exe 与播放内容）**

按设计文档 §7.2 验证：

1. 播放持续响的内容与持续安静的内容，把系统音量拖到 10% / 50% / 100%，确认两段内容音量变化量一致；
2. 播放中拖动音量，确认立即变化（≤1 个 500ms 轮询周期 + 约 70ms 平滑），没有 8 秒级过冲；
3. 在分段冻结状态拖动音量，确认立即生效；
4. 暂停 / 恢复，确认系统音量仍然生效，恢复后 AGC 正常归位；
5. 查看 `%LOCALAPPDATA%\AGC\logs\agc.log`：`vgain` 对应音量映射值，AGC `gainT/gain` 不因音量滑块改变；
6. 0% 与系统静音输出全零。

- [ ] **Step 4: 检查 git 状态**

Run: `git status --short`

Expected: 只剩工作区原有的未跟踪文件 `review_diff.txt`（未提交）。