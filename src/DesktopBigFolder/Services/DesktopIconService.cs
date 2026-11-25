// 文件：src\DesktopBigFolder\Services\DesktopIconService.cs
// 说明：桌面源文件的可见性服务。只改桌面根目录下直接子项的“隐藏”属性，
// 不移动、不复制、不删除任何文件；只清除本程序设置的标记，避免把用户原有设置改坏。
//
// v1.11.0：移除“系统级显示桌面图标开关”（HKCU\...\Explorer\Advanced\HideIcons）相关实现。
// 该开关只服务于“双击桌面隐藏图标”，产品已决定取消该功能；仍保留的是收纳必需的
// 单文件 Hidden 属性控制（入口只在 TryHideItem / TryRestoreItem）。

using System.IO;
using DesktopBigFolder.Models;
using DesktopBigFolder.Native;

namespace DesktopBigFolder.Services;

/// <summary>
/// 单个桌面源文件的 Hidden 属性控制：拖入大文件夹时隐藏，拖出/移除时按标记恢复。
///
/// 安全边界：
///  - 只处理桌面根目录下的直接子项，不递归处理文件夹内容；
///  - 只改文件属性，不写注册表、不移动/删除文件；
///  - 每个被隐藏的条目都用 HiddenByApp 标记，恢复时只清除本程序设置的属性；
///  - 关闭大文件夹进程前必须调用 RestoreAllItems，避免原文件“消失”。
/// </summary>
internal sealed class DesktopIconService
{
    /// <summary>
    /// 判断路径是否位于用户桌面或公共桌面根目录。只有这些直接子项才允许改 Hidden 属性；
    /// 从普通资源管理器目录拖入的文件不隐藏，避免影响用户其他工作目录。
    /// </summary>
    public static bool IsOnDesktop(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var full = Path.GetFullPath(path);
            var parent = Path.GetDirectoryName(full.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(parent)) return false;

            foreach (var desktop in DesktopDirectories())
            {
                if (string.Equals(
                        parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                        desktop.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                        StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch
        {
            // 路径异常时按“不在桌面”处理，宁可不改属性。
        }
        return false;
    }

    /// <summary>
    /// 隐藏单个桌面源文件/文件夹。只在条目成功加入大文件夹后调用。
    /// 原本已经是 Hidden 的条目不标记为 HiddenByApp，避免拖出时误把用户隐藏项显示出来。
    /// </summary>
    public bool TryHideItem(IconReference item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.SourcePath)) return false;
        if (!IsOnDesktop(item.SourcePath)) return false;

        try
        {
            if (!File.Exists(item.SourcePath) && !Directory.Exists(item.SourcePath))
                return false;

            var attributes = File.GetAttributes(item.SourcePath);
            if ((attributes & FileAttributes.Hidden) != 0)
            {
                // 已经隐藏：若这条是本程序登记的（退出时保留标记、属性已恢复后重启再隐藏），
                // 直接确认标记即可；否则说明是用户自己隐藏的，不接管、不标记。
                return item.HiddenByApp;
            }

            File.SetAttributes(item.SourcePath, attributes | FileAttributes.Hidden);
            item.HiddenByApp = true;
            NotifyItemChanged(item.SourcePath);
            LogService.Info($"已隐藏桌面源项：{Path.GetFileName(item.SourcePath)}");
            return true;
        }
        catch (Exception ex)
        {
            // 公共桌面（C:\Users\Public\Desktop）普通权限通常不可写，会走到这里；
            // 此时仍保留大文件夹引用，只记录日志（见 README 已知限制）。
            LogService.Warn($"隐藏桌面源项失败（将保持可见）：{item.SourcePath}；{ex.GetType().Name}");
            return false;
        }
    }

    /// <summary>
    /// 恢复单个桌面源项的 Hidden 属性。只有 HiddenByApp=true 才动属性，
    /// 且只清除 Hidden 位，保留只读、系统等其他属性。
    ///
    /// keepFlag=true 用于程序退出：把文件属性恢复成可见，但配置里保留 HiddenByApp 标记，
    /// 下次启动会按标记重新隐藏，避免“退出再启动后桌面图标又全部冒出来”。
    /// 删除大文件夹/移除条目时必须用 keepFlag=false，否则标记残留会导致误隐藏。
    /// </summary>
    public bool TryRestoreItem(IconReference item, bool keepFlag = false)
    {
        if (item is null || !item.HiddenByApp) return false;

        try
        {
            if (File.Exists(item.SourcePath) || Directory.Exists(item.SourcePath))
            {
                var attributes = File.GetAttributes(item.SourcePath);
                if ((attributes & FileAttributes.Hidden) != 0)
                {
                    File.SetAttributes(item.SourcePath, attributes & ~FileAttributes.Hidden);
                    NotifyItemChanged(item.SourcePath);
                }
            }
            if (!keepFlag) item.HiddenByApp = false;
            LogService.Info($"已恢复桌面源项显示：{Path.GetFileName(item.SourcePath)}");
            return true;
        }
        catch (Exception ex)
        {
            LogService.Warn($"恢复桌面源项失败：{item.SourcePath}；{ex.GetType().Name}");
            return false;
        }
    }

    /// <summary>
    /// 恢复所有大文件夹条目的桌面可见性。
    /// keepFlag=true 供退出流程使用（保留隐藏标记，重启后重新隐藏）；
    /// 删除视图/卸载前用 false，彻底清标记。
    /// </summary>
    public void RestoreAllItems(IEnumerable<BigFolderModel> folders, bool keepFlag = false)
    {
        foreach (var folder in folders)
        {
            foreach (var item in folder.Items)
                TryRestoreItem(item, keepFlag);
        }
    }

    /// <summary>
    /// 启动时把标记为 HiddenByApp 的条目重新隐藏。
    /// 用于进程异常退出后配置仍保留标记的场景；正常退出会先恢复并清标记。
    /// </summary>
    public void RehideAllItems(IEnumerable<BigFolderModel> folders)
    {
        foreach (var folder in folders)
        {
            foreach (var item in folder.Items)
            {
                if (item.HiddenByApp)
                    TryHideItem(item);
            }
        }
    }

    private static IEnumerable<string> DesktopDirectories()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        if (!string.IsNullOrWhiteSpace(user)) yield return user;
        if (!string.IsNullOrWhiteSpace(common)) yield return common;
    }

    /// <summary>通知 Shell 单个桌面项属性变化，让图标立即消失/出现。</summary>
    private static void NotifyItemChanged(string path)
    {
        try
        {
            NativeMethods.SHChangeNotify(
                NativeMethods.SHCNE_UPDATEITEM,
                NativeMethods.SHCNF_PATHW,
                path,
                IntPtr.Zero);
        }
        catch { }
    }
}
