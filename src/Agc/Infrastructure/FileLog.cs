using System.Text;

namespace Agc.Infrastructure;

public interface IAgcLogger { void Info(string m); void Warning(string m); void Error(string m); }

public sealed class FileLog : IAgcLogger, IDisposable
{
    private const long MaxBytes = 1024 * 1024;   // 1MB 触发轮转
    private readonly string _dir;
    private readonly int _maxFiles;
    private readonly object _lock = new();

    public FileLog(string dir, int maxFiles = 3)
    {
        _dir = dir; _maxFiles = Math.Max(1, maxFiles);
        Directory.CreateDirectory(dir);
    }

    private string CurrentPath => Path.Combine(_dir, "agc.log");

    private void Rotate()
    {
        for (int i = _maxFiles - 1; i >= 1; i--)
        {
            var src = Path.Combine(_dir, $"agc.log.{i - 1}");
            var dst = Path.Combine(_dir, $"agc.log.{i}");
            if (File.Exists(src)) File.Move(src, dst, overwrite: true);
        }
        var main = CurrentPath;
        if (File.Exists(main)) File.Move(main, Path.Combine(_dir, "agc.log.0"), overwrite: true);
    }

    public void Info(string m) => Write("INFO", m);
    public void Warning(string m) => Write("WARN", m);
    public void Error(string m) => Write("ERROR", m);

    private void Write(string level, string message)
    {
        lock (_lock)
        {
            try
            {
                var path = CurrentPath;
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                    Rotate();
                File.AppendAllText(path,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}", Encoding.UTF8);
            }
            catch { /* 日志失败不影响主流程 */ }
        }
    }

    public void Dispose() { }
}
