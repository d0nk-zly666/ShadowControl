using Microsoft.Win32;

namespace ShadowControl.App.Config;

/// <summary>
/// Manages HKCU\Software\Microsoft\Windows\CurrentVersion\Run\ShadowControl under standard user privileges.
/// </summary>
public static class AutoStartManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ShadowControl";

    public static bool IsEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            string? val = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static (bool Ok, string Message) SetEnabled(bool enabled)
    {
        try
        {
            using RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);

            if (enabled)
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    return (false, "无法获取当前可执行文件路径");
                }

                string command = $"\"{exePath}\" --minimized";
                key.SetValue(ValueName, command, RegistryValueKind.String);
                return (true, "已开启开机自启（静默托盘启动）");
            }

            if (key.GetValue(ValueName) is not null)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            return (true, "已关闭开机自启");
        }
        catch (Exception ex)
        {
            return (false, $"更新开机自启失败：{ex.Message}");
        }
    }
}
