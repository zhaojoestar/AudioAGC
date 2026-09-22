using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agc.Config;

public static class ConfigStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AGC", "config.json");

    public static AgcConfig Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new AgcConfig();
            var cfg = JsonSerializer.Deserialize<AgcConfig>(File.ReadAllText(path));
            if (cfg == null) throw new JsonException("null config");
            Clamp(cfg);
            return cfg;
        }
        catch (Exception)
        {
            // 损坏：备份原文件，返回默认值
            try
            {
                if (File.Exists(path) && !File.Exists(path + ".bak"))
                    File.Copy(path, path + ".bak", overwrite: false);
            }
            catch { /* 备份失败可忽略（磁盘满等） */ }
            return new AgcConfig();
        }
    }

    public static void Save(string path, AgcConfig cfg)
    {
        Clamp(cfg);
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(cfg, Options));
        File.Move(tmp, path, overwrite: true);   // 原子替换
    }

    private static void Clamp(AgcConfig cfg)
    {
        cfg.TargetLufs = Math.Clamp(cfg.TargetLufs, -30, -8);
        cfg.SegmentSilenceGapSec = Math.Clamp(cfg.SegmentSilenceGapSec, 3, 60);
        cfg.SegmentSilenceGateLufs = Math.Clamp(cfg.SegmentSilenceGateLufs, -80, -40);
    }
}
