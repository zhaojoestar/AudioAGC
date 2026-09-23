using Microsoft.Win32;

namespace Agc.Infrastructure;

/// <summary>自启项的存储抽象：生产实现读写 HKCU Run，测试用内存实现。</summary>
public interface IAutostartStore
{
    string? Read();
    void Write(string value);
    void Delete();
}

/// <summary><see cref="Autostart.Reconcile"/> 的结果。</summary>
public enum AutostartReconcileResult
{
    /// <summary>自启未启用：不碰注册表（因此也不会删除用户手工添加的项）。</summary>
    SkippedDisabled,

    /// <summary>注册表项已指向当前 exe，无需改动。</summary>
    Unchanged,

    /// <summary>注册表项指向别处，已改写为当前 exe。</summary>
    Repointed,

    /// <summary>读写注册表失败；调用方应记日志，但不得因此中断启动。</summary>
    Failed,
}

public static class Autostart
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "AGC";

    /// <summary>启停自启项（用户主动操作时调用）。</summary>
    public static void Apply(bool enabled)
    {
        var store = new RegistryAutostartStore();
        if (enabled) store.Write($"\"{Environment.ProcessPath}\"");
        else store.Delete();
    }

    /// <summary>
    /// 启动自愈：自启已启用但注册表项指向旧 exe 时（TFM / 输出目录变更后即会发生），纠偏到当前 exe。
    /// 停用时严格不写不删；任何注册表异常都收敛为 <see cref="AutostartReconcileResult.Failed"/>，不影响启动。
    /// </summary>
    public static AutostartReconcileResult Reconcile(bool enabled, string? currentExePath, IAutostartStore store)
    {
        if (!enabled) return AutostartReconcileResult.SkippedDisabled;

        var current = Normalize(currentExePath);
        if (current.Length == 0) return AutostartReconcileResult.Failed;   // 宁可不改，也不写入空路径

        try
        {
            // Windows 路径大小写不敏感；注册表里存的是带引号的全路径，故两侧都先规范化再比。
            if (string.Equals(Normalize(store.Read()), current, StringComparison.OrdinalIgnoreCase))
                return AutostartReconcileResult.Unchanged;

            store.Write($"\"{current}\"");
            return AutostartReconcileResult.Repointed;
        }
        catch
        {
            return AutostartReconcileResult.Failed;
        }
    }

    public static bool Get() => Registry.CurrentUser.OpenSubKey(Key)?.GetValue(Name) != null;

    /// <summary>去首尾空白、去包裹引号。仅用于比较与写入，不做 8.3 短名等完整路径规范化。</summary>
    private static string Normalize(string? value)
    {
        var s = (value ?? string.Empty).Trim();
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"') s = s[1..^1].Trim();
        return s;
    }
}

/// <summary><see cref="IAutostartStore"/> 的注册表实现（HKCU Run）。</summary>
public sealed class RegistryAutostartStore : IAutostartStore
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "AGC";

    public string? Read() => Registry.CurrentUser.OpenSubKey(Key)?.GetValue(Name) as string;

    public void Write(string value)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key)!;
        k.SetValue(Name, value);
    }

    public void Delete()
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key)!;
        k.DeleteValue(Name, throwOnMissingValue: false);
    }
}
