// 文件：src\DesktopBigFolder\Services\ShellIconService.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Native;

namespace DesktopBigFolder.Services;

/// <summary>
/// 从 Shell 提取高分辨率文件/应用图标，并做有界内存缓存。
/// 只读 Shell 图标，不加载、不执行被引用文件。
/// 必须在 STA 线程（WPF UI 线程）调用；返回值均已 Freeze。
/// </summary>
internal sealed class ShellIconService : IDisposable
{
    private const int IconSize = 96;

    /// <summary>
    /// LRU 上限。96×96 ARGB 图标约 36KB/个，128 项上限约 4.6MB；
    /// v1.5.0 从 160 收紧到 128，实际可命中的图标远少于该数量，
    /// 换取更低的常驻内存（缓存只影响提取次数，不影响正确性）。
    /// </summary>
    private const int CacheCapacity = 128;

    private readonly object _gate = new();
    private readonly Dictionary<string, LinkedListNode<CacheEntry>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<CacheEntry> _lru = new();
    private bool _disposed;

    public BitmapSource? GetIcon(string? path, string? iconResource = null, int iconIndex = 0)
    {
        if (_disposed || string.IsNullOrWhiteSpace(path)) return null;

        var key = BuildKey(path, iconResource, iconIndex);
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                return node.Value.Icon;
            }
        }

        var icon = Extract(path, iconResource, iconIndex);
        if (icon is null) return null;

        lock (_gate)
        {
            if (_disposed) return icon;
            if (_cache.TryGetValue(key, out var existing))
            {
                _lru.Remove(existing);
                _lru.AddFirst(existing);
                return existing.Value.Icon;
            }

            var node = _lru.AddFirst(new CacheEntry(key, icon));
            _cache[key] = node;
            while (_cache.Count > CacheCapacity && _lru.Last is { } last)
            {
                _cache.Remove(last.Value.Key);
                _lru.RemoveLast();
            }
        }
        return icon;
    }

    private static string BuildKey(string path, string? iconResource, int iconIndex)
    {
        long stamp = 0;
        try
        {
            if (File.Exists(path)) stamp = File.GetLastWriteTimeUtc(path).Ticks;
            else if (Directory.Exists(path)) stamp = Directory.GetLastWriteTimeUtc(path).Ticks;
        }
        catch { }
        return $"{path.ToLowerInvariant()}|{iconResource?.ToLowerInvariant()}|{iconIndex}|{stamp}";
    }

    private static BitmapSource? Extract(string path, string? iconResource, int iconIndex)
    {
        // 快捷方式优先使用其目标/图标资源，避免显示带箭头的小图标。
        var shellPath = path;
        if (!string.IsNullOrWhiteSpace(iconResource) && File.Exists(iconResource))
            shellPath = iconResource;

        var fromShellItem = TryShellItemImage(shellPath);
        if (fromShellItem is not null) return fromShellItem;

        // 兼容旧系统/特殊 Shell 项：退回 32px 大图标并高质量放大。
        var info = new NativeMethods.SHFILEINFO();
        var size = (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>();
        var result = NativeMethods.SHGetFileInfo(
            shellPath, 0, ref info, size, NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON);
        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            NativeMethods.DestroyIcon(info.hIcon);
        }
    }

    private static BitmapSource? TryShellItemImage(string path)
    {
        object? shellItem = null;
        try
        {
            var iid = ShellCom.IID_IShellItemImageFactory;
            ShellCom.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out shellItem);
            if (shellItem is not ShellCom.IShellItemImageFactory factory) return null;

            var hr = factory.GetImage(
                new ShellCom.SIZE(IconSize, IconSize),
                ShellCom.SIIGBF.ICONONLY | ShellCom.SIIGBF.BIGGERSIZEOK,
                out var hBitmap);
            if (hr < 0 || hBitmap == IntPtr.Zero) return null;
            try
            {
                var source = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                NativeMethods.DeleteObject(hBitmap);
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"图标提取失败：{Path.GetFileName(path)}；{ex.GetType().Name}");
            return null;
        }
        finally
        {
            if (shellItem is not null && Marshal.IsComObject(shellItem))
                Marshal.FinalReleaseComObject(shellItem);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _cache.Clear();
            _lru.Clear();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _cache.Clear();
            _lru.Clear();
        }
    }

    private sealed record CacheEntry(string Key, BitmapSource Icon);
}
