using System.Windows.Forms;
using Agc.App;
using Agc.Audio;
using Agc.Config;
using Agc.Dsp;
using Agc.Infrastructure;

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
        var gate = new SegmentGate(new SegmentGateOptions
        {
            Enabled = config.SegmentModeEnabled,
            SilenceGapSec = config.SegmentSilenceGapSec,
            SilenceGateLufs = config.SegmentSilenceGateLufs,
            UseSmtc = config.SegmentUseSmtc,
            UseSessionEvents = config.SegmentUseSessionEvents,
        });
        var pipeline = new Pipeline(meter, controller, smoother, limiter, gate);

        var logger = config.LoggingEnabled ? log : (IAgcLogger)new NullLogger();
        // 启动自愈：TFM / 输出目录变更后注册表自启项会指向旧 exe（且不再有人改写它），此处纠偏。
        // 停用自启时严格不碰注册表；失败只记日志，不拦启动。
        var reconcile = Autostart.Reconcile(config.Autostart, Environment.ProcessPath, new RegistryAutostartStore());
        if (reconcile == AutostartReconcileResult.Repointed)
            logger.Info($"autostart: repointed to \"{Environment.ProcessPath}\"");
        else if (reconcile == AutostartReconcileResult.Failed)
            logger.Warning("autostart: repoint failed (registry read/write error)");
        // 目标响度跟随系统音量（任务栏/音量键）：启动时推当前音量 → 目标响度与静音
        var volumeBinding = new SystemVolumeBinding(devices, pipeline, logger, config.TargetLufs);
        volumeBinding.Start();

        var engine = new AudioEngine(devices, pipeline, logger);

        // ②③ 边界信号源：任意线程回调 → gate pending（Tick 节拍消费）
        var smtcSource = new SmtcSegmentSource(logger);
        smtcSource.BoundaryDetected += () => pipeline.NotifySegmentBoundary(SegmentBoundarySource.Smtc);
        var sessionSource = new SessionSegmentSource(devices, logger);
        sessionSource.BoundaryDetected += () => pipeline.NotifySegmentBoundary(SegmentBoundarySource.AudioSession);
        Application.ApplicationExit += (_, _) => { sessionSource.Dispose(); smtcSource.Dispose(); };

        var tray = new TrayApp(config, ConfigStore.DefaultPath, devices, pipeline, engine,
            volumeBinding, logger, smtcSource, sessionSource);

        if (!config.FirstRunCompleted)
        {
            tray.RunFirstRunGuide();
            config.FirstRunCompleted = true;
            ConfigStore.Save(ConfigStore.DefaultPath, config);
        }
        else
        {
            // 已完成首启的常驻运行：首启向导是唯一会调 engine.Start() 的地方，
            // 此处必须显式启动引擎——否则第二次启动起程序只是空托盘、不处理音频。
            if (!engine.Start())
            {
                logger.Error("engine start failed: " + engine.LastStartError);
                MessageBox.Show("无法启动音频引擎：\n" + engine.LastStartError, "AGC",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                // 引擎进入自动重试：声卡恢复（启用/重装/采样率改回）后 ~2s 内自动启动，无需重启 AGC
            }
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
