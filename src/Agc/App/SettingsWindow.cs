using System.Drawing;
using System.Windows.Forms;
using Agc.Dsp;

namespace Agc.App;

public sealed class SettingsWindow : Form
{
    private readonly AgcConfig _config;
    private readonly string _configPath;
    private readonly DeviceManager _devices;
    private readonly Pipeline _pipeline;
    private readonly AudioEngine _engine;
    private readonly TrayApp _tray;
    private readonly System.Windows.Forms.Timer _uiTimer;

    private TrackBar _targetSlider = null!;
    private Label _targetLabel = null!;
    private Label _statusLabel = null!;
    private ComboBox _deviceCombo = null!;
    private CheckBox _autostartCheck = null!;
    private CheckBox _lowNotifyCheck = null!;
    private CheckBox _logCheck = null!;
    private Button _setDefaultBtn = null!;
    private Button _saveBtn = null!;

    public SettingsWindow(AgcConfig config, string configPath, DeviceManager devices,
        Pipeline pipeline, AudioEngine engine, TrayApp tray)
    {
        _config = config; _configPath = configPath; _devices = devices;
        _pipeline = pipeline; _engine = engine; _tray = tray;

        Text = "AGC 设置";
        ClientSize = new Size(420, 380);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;

        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), FlowDirection = FlowDirection.TopDown };
        Controls.Add(layout);

        // 目标响度
        layout.Controls.Add(new Label { Text = "目标响度（LUFS）" });
        _targetSlider = new TrackBar { Minimum = -30, Maximum = -8, TickFrequency = 2, Width = 360, Value = (int)Math.Clamp(_config.TargetLufs, -30, -8), MinimumSize = new Size(0, 40) };
        _targetSlider.Scroll += (_, _) => _targetLabel.Text = _targetSlider.Value + " LUFS";
        layout.Controls.Add(_targetSlider);
        _targetLabel = new Label { Text = _targetSlider.Value + " LUFS", AutoSize = true };
        layout.Controls.Add(_targetLabel);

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
                var cable = _devices.GetVirtualCableDevice();
                if (cable == null) { MessageBox.Show("未见 VB-Cable。", "AGC"); return; }
                _devices.SetDefaultPlaybackDevice(cable.ID);
                MessageBox.Show("已设置。", "AGC");
            }
            catch (Exception ex) { MessageBox.Show("设置失败: " + ex.Message, "AGC", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        layout.Controls.Add(_setDefaultBtn);

        // 自启 / 提示 / 日志
        _autostartCheck = new CheckBox { Text = "开机自启", Checked = _config.Autostart, AutoSize = true };
        _lowNotifyCheck = new CheckBox { Text = "主音量过低提示", Checked = _config.LowVolumeNotify, AutoSize = true };
        _logCheck = new CheckBox { Text = "日志", Checked = _config.LoggingEnabled, AutoSize = true };
        layout.Controls.Add(_autostartCheck);
        layout.Controls.Add(_lowNotifyCheck);
        layout.Controls.Add(_logCheck);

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
        var snap = _pipeline.Snapshot();
        string state = snap.Enabled ? "自动" : "已暂停";
        _statusLabel.Text =
            $"状态：{state}    响度：{FormatLufs(snap.MomentaryLufs)} LUFS（短时 {FormatLufs(snap.ShortTermLufs)}）" +
            $"\n增益：{snap.GainDb:F1} dB    集成：{FormatLufs(snap.IntegratedLufs)} LUFS";
    }

    private static string FormatLufs(double v) => double.IsFinite(v) ? v.ToString("F1") : "—";

    private void Save()
    {
        _config.TargetLufs = _targetSlider.Value;
        _config.OutputDeviceId = (_deviceCombo.SelectedItem as NAudio.CoreAudioApi.MMDevice)?.ID ?? "";
        _config.Autostart = _autostartCheck.Checked;
        _config.LowVolumeNotify = _lowNotifyCheck.Checked;
        _config.LoggingEnabled = _logCheck.Checked;
        ConfigStore.Save(_configPath, _config);
        Autostart.Apply(_config.Autostart);
        // 目标响度实时生效
        _pipeline.SetTargetLufs(_config.TargetLufs);
        MessageBox.Show("已保存", "AGC");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _uiTimer.Dispose();
        base.Dispose(disposing);
    }
}
