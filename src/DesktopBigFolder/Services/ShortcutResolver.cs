// 文件：src\DesktopBigFolder\Services\ShortcutResolver.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.IO;
using DesktopBigFolder.Native;

namespace DesktopBigFolder.Services;

/// <summary>
/// 路径规范化与 .lnk 解析。
/// 安全边界：
///  - 只接受本机绝对路径（拒绝 http/https、shell:、::{CLSID}、UNC）；
///  - 只接受已存在的文件或目录作为源；
///  - 不使用 cmd.exe / PowerShell 执行用户输入。
/// </summary>
internal static class ShortcutResolver
{
    /// <summary>把用户拖入的路径转换为可持久化的引用；失败返回 null。</summary>
    public static string? TryNormalizeSource(string? rawPath)
    {
        var path = CleanPath(rawPath);
        if (path is null) return null;
        if (!File.Exists(path) && !Directory.Exists(path)) return null;
        return path;
    }

    /// <summary>
    /// 解析 .lnk 或普通文件的目标，并校验目标存在。
    /// 返回 false 表示引用已失效（D4 第二类失效）。
    /// </summary>
    public static bool TryResolveTarget(string sourcePath, out string? targetPath, out string? iconPath, out int iconIndex)
    {
        targetPath = null;
        iconPath = null;
        iconIndex = 0;

        var source = TryNormalizeSource(sourcePath);
        if (source is null) return false;

        if (source.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            if (!ShellCom.TryReadShortcut(source, out var rawTarget, out var rawIcon, out var rawIndex,
                    out var hasIdList))
                return false;

            var target = CleanPath(rawTarget);
            if (target is not null && (File.Exists(target) || Directory.Exists(target)))
            {
                targetPath = target;
                if (!string.IsNullOrWhiteSpace(rawIcon))
                {
                    var icon = CleanPath(rawIcon, mustExist: false);
                    if (icon is not null)
                    {
                        iconPath = icon;
                        iconIndex = rawIndex;
                    }
                }
                return true;
            }

            // F2：部分 Store/驱动控制台快捷方式没有传统文件目标（GetPath 为空），
            // 但带有 Shell 目标 IDList，Explorer 双击可以正常打开。
            // 这里接受“空目标 + 有 IDList”的 .lnk，并让 LaunchService 继续把
            // .lnk 自身交给 ShellExecute；不解析、不执行 IDList 内容，保持安全边界。
            if (string.IsNullOrWhiteSpace(rawTarget) && hasIdList)
            {
                targetPath = null;
                iconPath = null;
                iconIndex = 0;
                return true;
            }

            // 目标路径非空但已不存在：按 D4 失效引用处理，避免留下空图标。
            return false;
        }

        // 普通文件/目录：目标就是自身。
        targetPath = source;
        return File.Exists(source) || Directory.Exists(source);
    }

    /// <summary>
    /// 清理并规范化路径。拒绝 URL、Shell 虚拟项、UNC、设备路径和非法字符。
    /// mustExist=false 时用于图标资源路径，只要求是绝对本地路径。
    /// </summary>
    public static string? CleanPath(string? rawPath, bool mustExist = true)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return null;
        var path = rawPath.Trim().Trim('"');
        if (path.Length == 0 || path.Length > 32_000) return null;
        if (path.Contains("://", StringComparison.OrdinalIgnoreCase)) return null;
        if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return null;
        if (path.StartsWith("::", StringComparison.Ordinal)) return null;
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return null;
        if (path.StartsWith(@"\\.\", StringComparison.Ordinal)) return null;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return null;

        try
        {
            path = Environment.ExpandEnvironmentVariables(path);
            if (!Path.IsPathFullyQualified(path)) return null;
            path = Path.GetFullPath(path);
            if (!Path.IsPathFullyQualified(path)) return null;
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return null;

            var root = Path.GetPathRoot(path);
            if (string.IsNullOrWhiteSpace(root) || root.Length < 2 || root[1] != ':') return null;
            var drive = new DriveInfo(root);
            if (drive.DriveType is DriveType.Network or DriveType.NoRootDirectory) return null;
            if (!drive.IsReady) return null;

            if (mustExist && !File.Exists(path) && !Directory.Exists(path)) return null;
            return path;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>用于工具提示和配置显示的名称，不参与路径解析。</summary>
    public static string BuildDisplayName(string sourcePath)
    {
        try
        {
            if (sourcePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                return Path.GetFileNameWithoutExtension(sourcePath);
            var trimmed = sourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(trimmed);
            return string.IsNullOrWhiteSpace(name) ? sourcePath : name;
        }
        catch
        {
            return sourcePath;
        }
    }
}
