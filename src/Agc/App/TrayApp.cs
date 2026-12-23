using System.Drawing;
using System.Windows.Forms;
using Agc.Audio;
using Agc.Config;
using Agc.Dsp;
using Agc.Infrastructure;

namespace Agc.App;

public sealed class TrayApp : ApplicationContext
{
    private readonly AgcConfig _config;
    private readonly string _configPath;
    private readonly DeviceManager _devices;
    private readonly Pipeline _pipeline;
    private readonly AudioEngine _engine;
    private readonly SystemVolumeBinding _volumeBinding;
    private readonly IAgcLogger _log;
    private readonly SmtcSegmentSource _smtcSource;
    private readonly SessionSegmentSource _sessionSource;

    private readonly NotifyIcon _icon;
    private bool _paused;
    private bool _lowVolumeNotified;

    public TrayApp(AgcConfig config, string configPath, DeviceManager devices,
        Pipeline pipeline, AudioEngine engine, SystemVolumeBinding volumeBinding, IAgcLogger log,
        SmtcSegmentSource smtcSource, SessionSegmentSource sessionSource)
    {
        _config = config; _configPath = configPath; _devices = devices;
        _pipeline = pipeline; _engine = engine; _volumeBinding = volumeBinding; _log = log;
        _smtcSource = smtcSource; _sessionSource = sessionSource;

        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Application,          // 可由后续资源替换
            Text = "AGC · 音量自动稳定中",
            Visible = true
        };
        var menu = new ContextMenuStrip();
        menu.Items.Add("启动/暂停自动音量", null, (_, _) => TogglePause());
        _pausedMenuItem = menu.Items[0];
        menu.Items.Add("设置...", null, (_, _) => ShowSettings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => { _icon.Visible = false; Application.Exit(); });
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => ShowSettings();
    }

    private ToolStripItem _pausedMenuItem = null!;
    private SettingsWindow? _settingsWindow;

    private void TogglePause()
    {
        _paused = !_paused;
        _pipeline.Enabled = !_paused;
        _pausedMenuItem.Text = _paused ? "恢复自动音量" : "启动/暂停自动音量";
        _icon.Text = StatusText();
        _log.Info(_paused ? "user paused (bypass)" : "user resumed");
    }

    private string StatusText() => _paused ? "AGC · 已暂停（旁路）"
        : _engine.IsRunning ? "AGC · 音量自动稳定中"
        : "AGC · 等待声卡…";

    private void ShowSettings()
    {
        if (_settingsWindow == null || _settingsWindow.IsDisposed)
        {
            _settingsWindow = new SettingsWindow(_config, _configPath, _devices, _pipeline, _engine,
                _volumeBinding, this, _smtcSource, _sessionSource);
            _settingsWindow.Show();
        }
        else { _settingsWindow.BringToFront(); }
    }

    /// 首启向导：先检测声卡，缺则引导下载；再询问设默认；再询问自启
    public void RunFirstRunGuide()
    {
        bool cable = _devices.IsVirtualCablePresent();
        if (!cable)
        {
            var r = MessageBox.Show(
                "未检测到 VB-Cable 虚拟声卡。\n\n请先访问 vb-audio.com/Cable 下载并安装 VB-CABLE，安装完成后点击“确定”。",
                "AGC - 需要虚拟声卡", MessageBoxButtons.OKCancel, MessageBoxIcon.Error);
            if (r != DialogResult.OK)
            {
                // 未安装则跳过启动流水线，先允许用户配置
                _log.Warning("first-run: cable not installed; pipeline not started");
                return;
            }
        }

        if (!_engine.Start())
        {
            MessageBox.Show("无法启动音频引擎：\n" + _engine.LastStartError, "AGC", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (MessageBox.Show(
                "将 VB-Cable 设为默认输出设备（推荐）？\n若想亲自控制，也可从系统设置手动修改。",
                "AGC - 默认设备", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
        {
            try
            {
                // 默认输出须指向“播放侧”端点（CABLE Input）——采集侧 CABLE Output 的 ID 不是播放端点，
                // 以它作默认播放是错误路由（旧实现正是传了采集端点 ID）。
                var render = _devices.GetVirtualCableRenderDevice();
                if (render == null) throw new InvalidOperationException("VB-Cable 播放端点（CABLE Input）不可用");
                _devices.SetDefaultPlaybackDevice(render.ID);
            }
            catch (Exception ex) { MessageBox.Show("自动设置失败，请手动设置：设置 → 系统 → 声音 → 输出设备。\n" + ex.Message, "AGC", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        if (MessageBox.Show("开机自动启动 AGC？", "AGC - 开机自启", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
        {
            _config.Autostart = true;
            Autostart.Apply(true);
        }
    }

    /// 每 100ms 调用的 UI 状态刷新（由 Program 的 Timer 驱动）
    private long _lastDiagTicks;   // TODO(temp): 体积音量诊断，验证后删除
    private const long DiagEveryMs = 2000;

    public void OnTickUi()
    {
        // 引擎未运行（启动失败/等待声卡）时图标明示，不显示误导性的“音量自动稳定中”
        string text = StatusText();
        if (_icon.Text != text) _icon.Text = text;

        if (_paused) return;
        var snap = _pipeline.Snapshot();
        long now = Environment.TickCount64;   // TODO(temp): 诊断日志
        if (now - _lastDiagTicks >= DiagEveryMs)
        {
            _lastDiagTicks = now;
            double input = double.IsFinite(snap.MomentaryLufs) ? snap.MomentaryLufs - snap.GainDb : double.NaN;
            _log.Info($"diag: vol={_volumeBinding.CurrentPercent}% vgain={snap.OutputGainDb:F1} gainT={snap.TargetDb:F1} gain={snap.GainDb:F1} " +
                      $"in={input:F1} mom={snap.MomentaryLufs:F1} st={snap.ShortTermLufs:F1} int={snap.IntegratedLufs:F1}");
        }
        if (snap.AtPositiveClamp && _config.LowVolumeNotify && !_lowVolumeNotified)
        {
            _lowVolumeNotified = true;
            _icon.ShowBalloonTip(5000, "AGC", "内容过轻：AGC 增益已达 +15 dB 上限；可提高系统音量（最多再 +8 dB）。", ToolTipIcon.Warning);
            _config.LowVolumeNotify = false;      // 一次性；设置窗可重新开启
            ConfigStore.Save(_configPath, _config);
        }
    }
}
