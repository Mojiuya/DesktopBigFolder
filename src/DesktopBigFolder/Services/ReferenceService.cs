// 文件：src\DesktopBigFolder\Services\ReferenceService.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.IO;
using DesktopBigFolder.Models;

namespace DesktopBigFolder.Services;

/// <summary>
/// 引用校验与新增。所有方法都不移动/复制/改写源文件，符合 A3。
/// 新增的 HiddenByApp 只改桌面源文件的“隐藏”属性，且拖出/移除时按标记恢复。
/// </summary>
internal sealed class ReferenceService
{
    /// <summary>条目因为源/目标失效被移除时触发，供 App 恢复桌面图标可见性。</summary>
    public event Action<IconReference>? ItemRemoved;

    /// <summary>
    /// 校验单条引用并更新 TargetPath/DisplayName。
    /// 返回 false 表示源或目标已不存在，调用方应把条目移除。
    /// </summary>
    public bool Validate(IconReference item)
    {
        if (item is null) return false;
        var source = ShortcutResolver.TryNormalizeSource(item.SourcePath);
        if (source is null) return false;
        if (!ShortcutResolver.TryResolveTarget(source, out var target, out var iconPath, out var iconIndex))
            return false;

        item.SourcePath = source;
        item.TargetPath = target;
        item.DisplayName = ShortcutResolver.BuildDisplayName(source);
        item.IconPath = iconPath;
        item.IconIndex = iconIndex;
        // F2：空目标 + 有 IDList 的 Store/特殊 .lnk 也已在 TryResolveTarget 内确认有效，
        // 这里不能再用 TargetPath 非空作为唯一条件，否则 spacedesk 一类图标会被再次拒绝。
        return true;
    }

    /// <summary>
    /// 新增路径。返回实际加入的条目数；重复项和无效项跳过。
    /// onAdded 用于 App 在条目真正加入后设置桌面隐藏属性，避免隐藏了却没进大文件夹。
    /// onSkipped 用于把“为什么没加进去”显式告知调用方（写入日志），不得静默跳过。
    /// </summary>
    public int AddPaths(BigFolderModel folder, IEnumerable<string> paths, Action<IconReference>? onAdded = null,
        Action<string, string>? onSkipped = null)
    {
        int added = 0;
        var existing = new HashSet<string>(
            folder.Items.Select(i => i.SourcePath),
            StringComparer.OrdinalIgnoreCase);

        foreach (var raw in paths)
        {
            var source = ShortcutResolver.TryNormalizeSource(raw);
            if (source is null)
            {
                onSkipped?.Invoke(raw, "不是存在的本机文件/文件夹（URL、UNC、Shell 虚拟项会被拒绝）");
                continue;
            }
            if (!existing.Add(source))
            {
                onSkipped?.Invoke(source, "该大文件夹已包含此项");
                continue;
            }
            if (!ShortcutResolver.TryResolveTarget(source, out var target, out var iconPath, out var iconIndex))
            {
                onSkipped?.Invoke(source, "快捷方式目标已失效或无法解析");
                continue;
            }

            var item = new IconReference
            {
                SourcePath = source,
                TargetPath = target,
                DisplayName = ShortcutResolver.BuildDisplayName(source),
                IconPath = iconPath,
                IconIndex = iconIndex
            };
            folder.Items.Add(item);
            onAdded?.Invoke(item);
            added++;
        }

        if (added > 0) folder.NotifyItemsChanged();
        return added;
    }

    /// <summary>
    /// 清除一个大文件夹内所有失效引用。D4 第二类失效在这里被消除：
    /// 目标被卸载/删除后，对应条目自动移除，界面不会留下空图标。
    /// </summary>
    public int RemoveInvalid(BigFolderModel folder)
    {
        int removed = 0;
        for (int i = folder.Items.Count - 1; i >= 0; i--)
        {
            if (Validate(folder.Items[i])) continue;
            var item = folder.Items[i];
            folder.Items.RemoveAt(i);
            ItemRemoved?.Invoke(item);
            removed++;
        }
        if (removed > 0)
            folder.NotifyItemsChanged();
        return removed;
    }

    /// <summary>校验全部文件夹，返回被移除的条目总数。</summary>
    public int RemoveInvalidAll(IEnumerable<BigFolderModel> folders)
    {
        int removed = 0;
        foreach (var folder in folders)
            removed += RemoveInvalid(folder);
        return removed;
    }

    /// <summary>在拖入/启动/展开前做一次轻量校验；不存在的条目立即移除。</summary>
    public bool ValidateForLaunch(IconReference item, BigFolderModel folder)
    {
        if (Validate(item)) return true;
        var index = folder.Items.IndexOf(item);
        if (index >= 0)
        {
            folder.Items.RemoveAt(index);
            ItemRemoved?.Invoke(item);
            folder.NotifyItemsChanged();
            LogService.Info("启动前校验失败，已移除失效引用。");
        }
        return false;
    }
}
