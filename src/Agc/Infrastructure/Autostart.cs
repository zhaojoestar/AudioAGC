using Microsoft.Win32;

namespace Agc.Infrastructure;

public static class Autostart
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "AGC";

    public static void Apply(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key)!;
        if (enabled) k.SetValue(Name, $"\"{Environment.ProcessPath}\"");
        else k.DeleteValue(Name, throwOnMissingValue: false);
    }

    public static bool Get() => Registry.CurrentUser.OpenSubKey(Key)?.GetValue(Name) != null;
}
