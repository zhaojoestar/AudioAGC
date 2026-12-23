using System.Drawing;
using System.Windows.Forms;
using Agc.Audio;
using Agc.Config;
using Agc.Dsp;
using Agc.Infrastructure;

namespace Agc.App;

public sealed class SettingsWindow : Form
{
    private readonly AgcConfig _config;
    private readonly string _configPath;
    private readonly DeviceManager _devices;
    private readonly Pipeline _pipeline;
    private readonly AudioEngine _engine;
    private readonly TrayApp _tray;
    private readonly SystemVolumeBinding _volumeBinding;
    private readonly System.Windows.Forms.Timer _uiTimer;

    private Label _volumeLabel = null!;
    private Label _statusLabel = null!;
    private ComboBox _deviceCombo = null!;
    private CheckBox _autostartCheck = null!;
    private CheckBox _lowNotifyCheck = null!;
    private CheckBox _logCheck = null!;
    private Button _setDefaultBtn = null!;
    private Button _saveBtn = null!;
    private CheckBox _segmentCheck = null!;
    private Label _gapLabel = null!;
    private NumericUpDown _gapInput = null!;
    private Label _gateLabel = null!;
    private NumericUpDown _gateInput = null!;
    private CheckBox _smtcCheck = null!;
    private CheckBox _sessionCheck = null!;
    private readonly SmtcSegmentSource _smtcSource;
    private readonly SessionSegmentSource _sessionSource;

    public SettingsWindow(AgcConfig config, string configPath, DeviceManager devices,
        Pipeline pipeline, AudioEngine engine, SystemVolumeBinding volumeBinding, TrayApp tray,
        SmtcSegmentSource smtcSource, SessionSegmentSource sessionSource)
    {
        _config = config; _configPath = configPath; _devices = devices;
        _pipeline = pipeline; _engine = engine; _volumeBinding = volumeBinding; _tray = tray;
        _smtcSource = smtcSource; _sessionSource = sessionSource;

        Text = "AGC 设置";
        ClientSize = new Size(420, 560);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;

        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), FlowDirection = FlowDirection.TopDown };
        Controls.Add(layout);

        // 系统音量：独立输出增益（任务栏/音量键调节）
        layout.Controls.Add(new Label { Text = "系统音量（输出增益）" });
        _volumeLabel = new Label { Text = FormatVolume(), AutoSize = true, ForeColor = SystemColors.GrayText };
        layout.Controls.Add(_volumeLabel);

        // 实时状态
        _statusLabel = new Label { AutoSize = true, Text = "状态：等待启动..." };
        layout.Controls.Add(_statusLabel);

        // 输出设备
        layout.Controls.Add(new Label { Text = "输出设备" });
        _deviceCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360 };
        var renderDevices = _devices.GetRenderDevices().ToList();
        foreach (var d in renderDevices) _deviceCombo.Items.Add(d);
        _deviceCombo.SelectedIndex = Math.Max(0,
            renderDevices.FindIndex(d => d.ID == _config.OutputDeviceId));
        _deviceCombo.SelectedIndexChanged += (_, _) =>
        {
            var d = _deviceCombo.SelectedItem as NAudio.CoreAudioApi.MMDevice;
            _engine.OutputDeviceId = d?.ID ?? "";
        };
        layout.Controls.Add(_deviceCombo);

        // 一键默认输出
        _setDefaultBtn = new Button { Text = "将 VB-Cable 设为默认输出", Width = 360 };
        _setDefaultBtn.Click += (_, _) =>
        {
            try
            {
                // 必须以“播放侧”端点（CABLE Input）为默认播放；采集侧 CABLE Output 不是播放端点
                var render = _devices.GetVirtualCableRenderDevice();
                if (render == null) { MessageBox.Show("未找到可用的 VB-Cable 播放端点（CABLE Input）。\n请先在声音设置中启用 VB-Cable。", "AGC"); return; }
                _devices.SetDefaultPlaybackDevice(render.ID);
                MessageBox.Show("已设置。", "AGC");
            }
            catch (Exception ex) { MessageBox.Show("设置失败: " + ex.Message, "AGC", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        layout.Controls.Add(_setDefaultBtn);

        // 自启 / 提示 / 日志
        _autostartCheck = new CheckBox { Text = "开机自启", Checked = _config.Autostart, AutoSize = true };
        _lowNotifyCheck = new CheckBox { Text = "内容过轻提示（AGC 增益上限）", Checked = _config.LowVolumeNotify, AutoSize = true };
        _logCheck = new CheckBox { Text = "日志", Checked = _config.LoggingEnabled, AutoSize = true };
        layout.Controls.Add(_autostartCheck);
        layout.Controls.Add(_lowNotifyCheck);
        layout.Controls.Add(_logCheck);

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

        // 保存/关闭
        _saveBtn = new Button { Text = "保存", Width = 100, AutoSize = false, Height = 30 };
        _saveBtn.Click += (_, _) => Save();
        layout.Controls.Add(_saveBtn);

        _uiTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _uiTimer.Tick += (_, _) => RefreshStatus();
        _uiTimer.Start();
    }

    private void RefreshStatus()
    {
        _volumeLabel.Text = FormatVolume();
        var snap = _pipeline.Snapshot();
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
    }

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

    private string FormatVolume()
    {
        int p = _volumeBinding.CurrentPercent;
        string head = p < 0
            ? "无音量端点信息，输出增益 0 dB"
            : $"当前 {p}% · 输出增益 {_volumeBinding.CurrentGainDb:F1} dB（名义 {UserVolumeCurve.ToNominalLufs(p, _config.TargetLufs):F1} LUFS）";
        if (_volumeBinding.CurrentMuted) head += "（已静音）";
        return $"跟随系统音量 · {head}";
    }

    private static string FormatLufs(double v) => double.IsFinite(v) ? v.ToString("F1") : "—";

    private void Save()
    {
        _config.OutputDeviceId = (_deviceCombo.SelectedItem as NAudio.CoreAudioApi.MMDevice)?.ID ?? "";
        _config.Autostart = _autostartCheck.Checked;
        _config.LowVolumeNotify = _lowNotifyCheck.Checked;
        _config.LoggingEnabled = _logCheck.Checked;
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
        ConfigStore.Save(_configPath, _config);
        Autostart.Apply(_config.Autostart);
        MessageBox.Show("已保存", "AGC");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _uiTimer.Dispose();
        base.Dispose(disposing);
    }
}
