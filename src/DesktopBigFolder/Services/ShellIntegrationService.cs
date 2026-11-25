// 文件：src\DesktopBigFolder\Services\ShellIntegrationService.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.Diagnostics;
using DesktopBigFolder.Native;
using Microsoft.Win32;

namespace DesktopBigFolder.Services;

/// <summary>
/// Explorer 桌面右键菜单集成（A1）。
///
/// 取舍：不向 Explorer 注入、不 subclass SysListView32，只写当前用户
/// HKCU\Software\Classes\DesktopBackground\Shell 的标准 Shell 动词。
/// 该入口显示在桌面背景右键菜单的顶层（不是“新建”子菜单内），
/// 因为“新建”子菜单没有稳定的官方扩展点；详见 README 已知限制。
/// </summary>
internal sealed class ShellIntegrationService
{
    private const string KeyPath = @"Software\Classes\DesktopBackground\Shell\DesktopBigFolder";
    private const string CommandKeyPath = KeyPath + @"\command";

    private readonly string _executablePath;

    public ShellIntegrationService(string executablePath)
    {
        _executablePath = executablePath;
    }

    /// <summary>
    /// 注册/修复右键菜单。
    ///
    /// F1/F4 关键：安装器以管理员权限运行时不能安全写 HKCU（可能写到管理员账户），
    /// 因此正式安装版由安装器写 HKLM 的 Shell 动词；主程序启动时检测到 HKLM 已存在，
    /// 只清理旧版可能留下的 HKCU 项，不重复注册。便携运行（无 HKLM）才回退写 HKCU。
    /// 命令统一使用 --new-folder-at-cursor，由主程序在鼠标位置创建。
    /// </summary>
    public bool Register()
    {
        try
        {
            if (IsMachineWideRegistered())
            {
                RemoveLegacyUserRegistration();
                NotifyShellChanged();
                return true;
            }

            using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
            if (key is null) return false;
            key.SetValue("MUIVerb", "新建大文件夹", RegistryValueKind.String);
            key.SetValue("Icon", $"\"{_executablePath}\",0", RegistryValueKind.String);
            key.SetValue("Position", "Top", RegistryValueKind.String);
            using var command = Registry.CurrentUser.CreateSubKey(CommandKeyPath, writable: true);
            command?.SetValue(string.Empty, $"\"{_executablePath}\" --new-folder-at-cursor", RegistryValueKind.String);
            NotifyShellChanged();
            return true;
        }
        catch (Exception ex)
        {
            LogService.Error("注册桌面右键菜单失败。", ex);
            return false;
        }
    }

    /// <summary>通知 Shell 刷新桌面右键菜单；失败不影响注册结果。</summary>
    private static void NotifyShellChanged()
    {
        try
        {
            NativeMethods.SHChangeNotify(NativeMethods.SHCNE_ASSOCCHANGED, NativeMethods.SHCNF_IDLIST,
                IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
    }

    /// <summary>只读检测安装器写入的 HKLM 项；主程序保持 asInvoker，不尝试写 HKLM。</summary>
    public static bool IsMachineWideRegistered()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(KeyPath);
            return key?.GetValue("MUIVerb") is string;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>覆盖安装时清理旧版写进 HKCU 的同名项，避免桌面右键出现两个“新建大文件夹”。</summary>
    private static void RemoveLegacyUserRegistration()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(KeyPath, throwOnMissingSubKey: false);
        }
        catch (Exception ex)
        {
            LogService.Warn($"清理旧版 HKCU 右键菜单失败：{ex.GetType().Name}");
        }
    }

    /// <summary>卸载时调用；失败不影响后续清理，安装器也会删除同一注册表键。</summary>
    public void Unregister()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(KeyPath, throwOnMissingSubKey: false);
        }
        catch (Exception ex)
        {
            LogService.Error("移除桌面右键菜单失败。", ex);
        }
    }

    /// <summary>当前运行的 exe 绝对路径；单文件发布时指向安装目录里的 exe。</summary>
    public static string CurrentExecutablePath
    {
        get
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(path)) return path!;
            using var process = Process.GetCurrentProcess();
            return process.MainModule?.FileName ?? string.Empty;
        }
    }

    // ---------------------------------------------------------------------
    // 桌面右键菜单（v1.9.0：只保留本程序自己的动词注册）
    //
    // 历史说明：v1.8.0 曾提供“把资源管理器切回经典右键菜单”的开关（HKCU 下一个 CLSID
    // 空 InprocServer32），并配套一个重启资源管理器的操作。该开关会**改变整个系统**的
    // 右键菜单样式（所有程序都退回 Win10 样式），而且从 Windows 11 24H2 起系统已不再
    // 响应这个 CLSID —— 实测切换后菜单没有任何变化。v1.9.0 按需求把这项功能整体移除，
    // 不再写任何与右键菜单样式相关的注册表键。
    //
    // 现在只做一件事：把「新建大文件夹」注册到 DesktopBackground\Shell。
    // Windows 11 会把它收在「显示更多选项」里（Shift + 右键可直接看到），
    // 这是未打包程序绕不过去的系统策略，README 的「已知限制」里已如实说明。
    // ---------------------------------------------------------------------
}

