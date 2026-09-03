using System.Windows.Forms;
using Agc.App;
using Agc.Dsp;

namespace Agc;

internal static class Program
{
    private const string MutexName = "AGC_SingleInstance";
    private static Mutex? _mutex;

    [STAThread]
    private static void Main()
    {
        _mutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("AGC 已在运行（已激活托盘图标）。", "AGC",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();

        var config = ConfigStore.Load(ConfigStore.DefaultPath);
        var log = new FileLog(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AGC", "logs"));
        var devices = new DeviceManager();
        var meter = new LoudnessMeter(new KWeighting());
        var controller = new GainController(new GainControllerOptions { TargetLufs = config.TargetLufs });
        var smoother = new GainSmoother();
        var limiter = new PeakLimiter();
        var pipeline = new Pipeline(meter, controller, smoother, limiter);

        var logger = config.LoggingEnabled ? log : (IAgcLogger)new NullLogger();
        var engine = new AudioEngine(devices, pipeline, logger);

        var tray = new TrayApp(config, ConfigStore.DefaultPath, devices, pipeline, engine, logger);

        if (!config.FirstRunCompleted)
        {
            tray.RunFirstRunGuide();
            config.FirstRunCompleted = true;
            ConfigStore.Save(ConfigStore.DefaultPath, config);
        }

        // 控制节拍：100ms（UI 线程 Timer：同时驱动 pipeline.Tick 与托盘状态刷新）
        var timer = new System.Windows.Forms.Timer { Interval = 100 };
        timer.Tick += (_, _) =>
        {
            pipeline.Tick();
            tray.OnTickUi();          // 主音量过低气泡、图标状态等
        };
        timer.Start();

        Application.Run(tray);
    }

    private sealed class NullLogger : IAgcLogger
    {
        public void Info(string m) { }
        public void Warning(string m) { }
        public void Error(string m) { }
    }
}
