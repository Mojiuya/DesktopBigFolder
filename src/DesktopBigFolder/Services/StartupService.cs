// 文件：src\DesktopBigFolder\Services\StartupService.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using Microsoft.Win32;

namespace DesktopBigFolder.Services;

/// <summary>
/// 当前用户开机启动项（HKCU Run）。安装器会写入，托盘开关也会同步维护。
/// 卸载时安装器删除该值，满足 D4“无自启项残留”。
/// </summary>
internal sealed class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DesktopBigFolder";

    public bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                var value = key?.GetValue(ValueName) as string;
                return !string.IsNullOrWhiteSpace(value);
            }
            catch
            {
                return false;
            }
        }
    }

    public void SetEnabled(bool enabled, string executablePath)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (key is null) return;
            if (enabled)
                key.SetValue(ValueName, $"\"{executablePath}\" --autostart", RegistryValueKind.String);
            else
                key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            LogService.Error("更新开机启动项失败。", ex);
        }
    }
}
