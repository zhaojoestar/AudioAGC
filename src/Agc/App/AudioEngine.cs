using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Agc.Dsp;

namespace Agc.App;

/// WASAPI 采集虚拟声卡（48kHz PCM，任意编码/位深）→ float32 立体声 → Pipeline → 渲染到真实设备。
/// 设备变化时自动重启。非 48kHz 的虚拟声卡配置会抛异常并引导用户在声卡控制面板改回。
public sealed class AudioEngine : IDisposable
{
    public const int PipelineRate = 48000;

    private readonly DeviceManager _devices;
    private readonly Pipeline _pipeline;
    private readonly IAgcLogger _log;
    private readonly object _lock = new();

    private WasapiCapture? _capture;
    private WasapiOut? _renderer;
    private CaptureFormatConverter? _converter;
    private FrameRing? _ring;
    private bool _running;
    private bool _wantRunning;
    private string _lastError = "";
    private string _fixedOutputId = "";
    private long _lastErrLogTicks;
    private int _devChangeScheduled;
    private readonly System.Threading.Timer _retryTimer;
    private const int RetryMs = 2000;
    private const int DeviceChangeDebounceMs = 300;

    public AudioEngine(DeviceManager devices, Pipeline pipeline, IAgcLogger log)
    {
        _devices = devices; _pipeline = pipeline; _log = log;
        _devices.DevicesChanged += OnDevicesChanged;
        // 心跳：引擎未运行时（启动失败/声卡暂时不可用）每 2s 静默重试，设备恢复后自动启动
        _retryTimer = new System.Threading.Timer(_ => EnsureRunning(), null, RetryMs, RetryMs);
    }

    public bool IsRunning => _running;

    /// 最近一次启动失败的详情（供调用方对话框/状态呈现，重试期间保持最新）
    public string LastStartError => _lastError;

    /// ""：跟随系统默认输出；否则固定指定设备 ID
    public string OutputDeviceId
    {
        get => _fixedOutputId;
        set
        {
            _fixedOutputId = value;
            lock (_lock)
            {
                if (!_wantRunning) return;
                if (_running) { try { StopInternal(); } catch { } }
                TryStartLocked();
            }
        }
    }

    /// 启动（首启向导/常驻启动调用）。失败返回 false 并记录原因（LastStartError），
    /// 引擎随后自动重试（2s 心跳 + 设备变更），调用方只需向用户提示一次。
    public bool Start()
    {
        lock (_lock)
        {
            _wantRunning = true;
            if (_running) return true;
            return TryStartLocked();
        }
    }

    public void Stop()
    {
        lock (_lock) { StopInternal(); _running = false; _wantRunning = false; }
    }

    /// 设备变更 → 去抖后按需重启；变更风暴（如手柄频繁插拔）期间合并为一次。
    private void OnDevicesChanged()
    {
        if (Interlocked.CompareExchange(ref _devChangeScheduled, 1, 0) != 0) return;
        Task.Run(async () =>
        {
            try { await Task.Delay(DeviceChangeDebounceMs); }
            finally { Interlocked.Exchange(ref _devChangeScheduled, 0); }
            lock (_lock)
            {
                if (!_wantRunning) return;
                if (_running)
                {
                    try { StopInternal(); } catch { }
                    // 停掉后即使本次启动失败也不放弃：后续心跳仍会重试。
                    // 旧实现 _running=false 后永远不再启动——用户重新启用声卡也无声，本次根因之一。
                }
                TryStartLocked();
            }
        });
    }

    /// 心跳：引擎未运行时重试；运行中空转（每 2s 一次，成本可忽略）
    private void EnsureRunning()
    {
        lock (_lock)
        {
            if (!_wantRunning || _running) return;
            TryStartLocked();
        }
    }

    /// 无异常版本：一切失败走 _lastError + 节流日志
    private bool TryStartLocked()
    {
        try
        {
            StartInternal();
            _running = true;
            _lastError = "";
            return true;
        }
        catch (Exception ex)
        {
            _running = false;
            _lastError = ex.Message;
            try { StopInternal(); } catch { }       // 清理启动中途失败的半初始化捕获/渲染
            LogStartFailure(ex);
            return false;
        }
    }

    /// 失败日志节流（心跳 2s 重试一次；只记 30s 内第一声）
    private void LogStartFailure(Exception ex)
    {
        long now = Environment.TickCount64;
        if (now - _lastErrLogTicks < 30_000) return;
        _lastErrLogTicks = now;
        _log.Warning("engine start failed: " + ex.Message + " (retrying)");
    }

    private void StopInternal()
    {
        try { _capture?.StopRecording(); } catch { }
        _capture?.Dispose(); _capture = null;
        _renderer?.Dispose(); _renderer = null;
        _converter = null;
        _ring = null;
    }

    private void StartInternal()
    {
        var (cable, foundDisabled) = _devices.FindVirtualCable();
        if (cable == null)
            throw new InvalidOperationException(foundDisabled
                ? "VB-Cable 虚拟声卡处于“已禁用”状态（并非未安装）。请在 设置 → 系统 → 声音 → 声音控制面板（播放/录制）→ 显示禁用的设备 → 启用 CABLE Input / CABLE Output。启用后 AGC 将自动恢复。"
                : "未检测到 VB-Cable 虚拟声卡");
        var render = ResolveRenderDevice() ??
            throw new InvalidOperationException("没有可用的输出设备");

        var mix = cable.AudioClient.MixFormat;
        if (mix.SampleRate != PipelineRate)
            throw new InvalidOperationException(
                "VB-Cable 采样率不是 48kHz。请在控制面板 → VB-Cable 属性 → 高级 → 采样率改为 48kHz");

        // 100ms@48k 环形缓冲（缓解捕获回调与渲染拉取的轻微抖动）
        _ring = new FrameRing(PipelineRate / 10);
        _converter = new CaptureFormatConverter(mix, _pipeline, _ring);
        _capture = new WasapiCapture(cable);
        _capture.DataAvailable += (s, e) => _converter.OnBytes(e.Buffer, e.BytesRecorded);

        _renderer = CreateWasapiOut(render, _ring, render.AudioClient.MixFormat);
        try
        {
            _renderer.Init(new RingToMixProvider(_ring, render.AudioClient.MixFormat));
            _renderer.Play();
        }
        catch (COMException ex) when (ex.HResult is (unchecked((int)0x8889000A)))
        {
            // AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED：某些虚拟设备（如 VB-Cable）在 eventSync=true
            // 且缓冲区未对齐时抛错。NAudio 推荐的处理：取消、改回 non-event sync 重试。
            _log.Warning("renderer buffer not aligned (0x8889000A); retrying with eventSync=false");
            _renderer.Dispose();
            _renderer = CreateWasapiOut(render, _ring, render.AudioClient.MixFormat, eventSync: false);
            _renderer.Init(new RingToMixProvider(_ring, render.AudioClient.MixFormat));
            _renderer.Play();
        }
        _capture.StartRecording();
        _log.Info($"engine running: {cable.FriendlyName} → {render.FriendlyName} " +
                  $"({render.AudioClient.MixFormat.SampleRate} Hz)");
    }

    private static WasapiOut CreateWasapiOut(MMDevice render, FrameRing ring, WaveFormat mix, bool eventSync = true)
        => new(render, AudioClientShareMode.Shared, eventSync, 100);

    private MMDevice? ResolveRenderDevice()
    {
        if (!string.IsNullOrEmpty(_fixedOutputId))
        {
            var fixedDev = _devices.GetRenderDevices().FirstOrDefault(d => d.ID == _fixedOutputId);
            if (fixedDev != null && !IsCableRender(fixedDev)) return fixedDev;
        }
        // 默认跟随系统默认输出，但**绝不允许路由回虚拟卡**（否则采集-渲染回环：
        // 播放器 → CABLE → 引擎 → CABLE → 播放器，声音死循环/静音）。
        // 因此过滤 CABLE 端点：先看默认输出，若它恰是 CABLE（刚装驱动时常见），
        // 回退到第一个真实（非 CABLE）渲染设备。
        var def = _devices.GetDefaultRenderDevice();
        if (def != null && !IsCableRender(def)) return def;
        return _devices.GetRenderDevices().FirstOrDefault(d => !IsCableRender(d));
    }

    private static bool IsCableRender(MMDevice d) => DeviceManager.IsCableRenderDeviceName(d.FriendlyName, d.ID);

    public void Dispose() { _retryTimer.Dispose(); Stop(); }
}

/// 采集侧：任意 PCM 字节 → float32 双声道 48k → Pipeline.Process → 结果写入 FrameRing
sealed class CaptureFormatConverter
{
    private readonly Pipeline _pipeline;
    private readonly FrameRing _ring;
    private readonly int _bytesPerSample;
    private readonly bool _isFloat;
    private readonly int _channels;
    private float[] _outL = new float[8192];
    private float[] _outR = new float[8192];

    public CaptureFormatConverter(WaveFormat src, Pipeline pipeline, FrameRing ring)
    {
        _pipeline = pipeline;
        _ring = ring;
        _channels = src.Channels;
        _bytesPerSample = src.BitsPerSample / 8;
        _isFloat = AudioFormats.IsIeeeFloat(src);
    }

    public void OnBytes(byte[] buffer, int bytes)
    {
        if (bytes <= 0) return;
        int frames = bytes / (_bytesPerSample * _channels);
        if (frames <= 0) return;
        if (_outL.Length < frames)
        {
            _outL = new float[frames + 1024];
            _outR = new float[frames + 1024];
        }
        if (_channels >= 2)
        {
            for (int i = 0; i < frames; i++)
            {
                _outL[i] = ReadSample(buffer, i * 2);
                _outR[i] = ReadSample(buffer, i * 2 + 1);
            }
        }
        else
        {
            for (int i = 0; i < frames; i++)
            {
                float s = ReadSample(buffer, i);
                _outL[i] = s; _outR[i] = s;     // 单声道复制两路
            }
        }
        _pipeline.Process(new[] { _outL, _outR }, frames);
        _ring.Write(_outL, _outR, frames);      // 处理后（含增益）的结果入环
    }

    private float ReadSample(byte[] b, int frame)
    {
        int off = frame * _bytesPerSample;
        if (off + _bytesPerSample > b.Length) return 0;
        if (_isFloat) return BitConverter.ToSingle(b, off);
        if (_bytesPerSample == 2) return BitConverter.ToInt16(b, off) / 32768f;
        if (_bytesPerSample == 3)
        {
            int v = b[off] | (b[off + 1] << 8) | (b[off + 2] << 16);
            if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
            return v / 8388608f;      // 24bit
        }
        if (_bytesPerSample == 4) return BitConverter.ToInt32(b, off) / 2147483648f;
        return 0;
    }
}

/// 单写单读环形缓冲（帧级，float 立体声）。写入超容时丢最旧帧（音频实时性优先）。
sealed class FrameRing
{
    private readonly float[] _l, _r;
    private readonly int _cap;
    private int _writePos;
    private int _readPos;

    public FrameRing(int capacityFrames)
    {
        _cap = Math.Max(2, capacityFrames);   // 至少留一格，区分空/满
        _l = new float[_cap];
        _r = new float[_cap];
    }

    public void Write(float[] left, float[] right, int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            if (IsFull)
                _readPos = (_readPos + 1) % _cap;   // 满：丢最旧一帧
            _l[_writePos] = left[i];
            _r[_writePos] = right[i];
            _writePos = (_writePos + 1) % _cap;
        }
    }

    /// 有数据且未满
    public bool CanRead => _writePos != _readPos;

    /// 环形缓冲满 = 写指针追上读指针前一位
    private bool IsFull => (_writePos + 1) % _cap == _readPos;

    public bool Read(out float l, out float r)
    {
        if (!CanRead) { l = 0; r = 0; return false; }
        l = _l[_readPos]; r = _r[_readPos];
        _readPos = (_readPos + 1) % _cap;
        return true;
    }
}

/// 渲染侧：从 FrameRing 拉帧 → 设备 MixFormat（16bit / float 交错，1-2ch），空则补静音
sealed class RingToMixProvider : IWaveProvider
{
    private readonly FrameRing _ring;
    private readonly WaveFormat _format;
    private readonly bool _isFloatOut;
    private readonly bool _mono;
    private readonly byte[] _sampleBytes;

    public RingToMixProvider(FrameRing ring, WaveFormat mix)
    {
        _ring = ring;
        _format = mix;
        _isFloatOut = AudioFormats.IsIeeeFloat(mix);
        _mono = mix.Channels == 1;
        _sampleBytes = new byte[_isFloatOut ? 4 : 2];
    }

    public WaveFormat WaveFormat => _format;

    public int Read(byte[] buffer, int offset, int count)
    {
        int blockAlign = _format.BlockAlign;
        int frames = count / blockAlign;
        int written = 0;
        for (int i = 0; i < frames; i++)
        {
            float l, r;
            bool has = _ring.Read(out l, out r);
            if (!has) { l = 0; r = 0; }              // 欠载：补静音
            if (_isFloatOut)
            {
                WriteSample(buffer, offset + written, l); written += 4;
                if (!_mono) { WriteSample(buffer, offset + written, r); written += 4; }
            }
            else
            {
                short sl = ToInt16(l);
                Buffer.BlockCopy(new[] { (byte)(sl & 0xFF), (byte)(sl >> 8) }, 0, buffer, offset + written, 2);
                written += 2;
                if (!_mono)
                {
                    short sr = ToInt16(r);
                    Buffer.BlockCopy(new[] { (byte)(sr & 0xFF), (byte)(sr >> 8) }, 0, buffer, offset + written, 2);
                    written += 2;
                }
            }
        }
        return written;
    }

    private void WriteSample(byte[] buffer, int offset, float s)
    {
        byte[] b = BitConverter.GetBytes(s);
        Buffer.BlockCopy(b, 0, buffer, offset, 4);
    }

    private static short ToInt16(float s) => (short)(Math.Clamp(s, -1f, 1f) * 32767f);
}

/// Extensible 格式的 SubFormat GUID 00000003-0000-0010-8000-00AA00389B71 = KSDATAFORMAT_SUBTYPE_IEEE_FLOAT。
/// NAudio 的 WaveFormat.Encoding 对多数设备返回 Extensible 而非 IeeeFloat（即使实际是 float 数据），
/// 仅按 Encoding 判定会把 float32 的位模式当作 int32 解释，导致响度测量下溢与渲染字节错位。
static class AudioFormats
{
    public static bool IsIeeeFloat(WaveFormat fmt) =>
        fmt.Encoding == WaveFormatEncoding.IeeeFloat ||
        (fmt is WaveFormatExtensible ext &&
         ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));
}
