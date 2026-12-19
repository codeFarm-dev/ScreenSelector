using Microsoft.Win32;

namespace ScreenSelector.Services;

/// <summary>
/// 通过当前用户注册表 Run 项管理开机自启动（无需管理员权限，启动时携带 --minimized 参数静默驻留托盘）。
/// </summary>
public static class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ScreenSelector";
    public const string MinimizedArg = "--minimized";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var value = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public static (bool Success, string Message) SetEnabled(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);

            if (enable)
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    return (false, "无法获取当前程序路径。");
                }

                key.SetValue(ValueName, $"\"{exePath}\" {MinimizedArg}", RegistryValueKind.String);
                return (true, "已开启开机自启动（启动后静默驻留系统托盘）。");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                return (true, "已关闭开机自启动。");
            }
        }
        catch (Exception ex)
        {
            return (false, $"设置开机自启动失败：{ex.Message}");
        }
    }
}
