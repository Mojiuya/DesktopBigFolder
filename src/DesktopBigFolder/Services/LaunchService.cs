// 文件：src\DesktopBigFolder\Services\LaunchService.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.Diagnostics;
using System.IO;
using DesktopBigFolder.Models;

namespace DesktopBigFolder.Services;

/// <summary>
/// 启动/打开引用。B2 要求先校验登记引用、路径规范化与存在性检查；
/// 本类只把已验证的本地路径交给 ShellExecute，不拼接命令行参数。
/// </summary>
internal sealed class LaunchService
{
    private readonly ReferenceService _references;

    public LaunchService(ReferenceService references)
    {
        _references = references;
    }

    public bool TryActivate(BigFolderModel folder, IconReference item)
    {
        if (!_references.ValidateForLaunch(item, folder))
        {
            LogService.Warn("拒绝启动：引用已失效或路径非法。");
            return false;
        }

        // .lnk 用快捷方式自身交给 ShellExecute，保留目标参数/工作目录/运行方式；
        // 普通文件/文件夹直接打开源路径。两者都先经过 ValidateForLaunch。
        var path = item.IsShortcut ? item.SourcePath : item.LaunchPath;
        var normalized = ShortcutResolver.CleanPath(path);
        if (normalized is null)
        {
            LogService.Warn("拒绝启动：路径未通过二次规范化。");
            return false;
        }

        try
        {
            // UseShellExecute=true 让 .lnk 按用户注册的 Shell 行为打开；
            // 不传 Arguments，不经过 cmd.exe，避免命令行拼接注入。
            var info = new ProcessStartInfo
            {
                FileName = normalized,
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(normalized) ?? string.Empty
            };
            Process.Start(info);
            return true;
        }
        catch (Exception ex)
        {
            LogService.Error("启动失败。", ex);
            return false;
        }
    }

    /// <summary>在资源管理器中选中源文件（不执行目标）。</summary>
    public void RevealInExplorer(IconReference item)
    {
        var path = ShortcutResolver.CleanPath(item.SourcePath);
        if (path is null) return;
        try
        {
            // 文件名不允许包含双引号，路径已规范化，使用 explorer 的选择参数是安全的。
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            LogService.Error("打开资源管理器失败。", ex);
        }
    }
}
