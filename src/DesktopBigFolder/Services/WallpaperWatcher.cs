// 文件：src\DesktopBigFolder\Services\WallpaperWatcher.cs
// 说明：壁纸变化监听（v1.10.0）。只读壁纸文件的路径/大小/写入时间与系统通知，
//       不读取、不上传任何文件内容。

using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using DesktopBigFolder.Models;
using Microsoft.Win32;

namespace DesktopBigFolder.Services;

/// <summary>一次壁纸快照。记录路径 + 文件属性，作为“是否换过壁纸”的判据。</summary>
internal readonly record struct WallpaperStamp(string Path, long Length, long WriteTicks)
{
    public bool IsEmpty => string.IsNullOrEmpty(Path);
}

/// <summary>
/// 壁纸变化监听。
///
/// 为什么需要三层：
///  ① <see cref="SystemEvents.UserPreferenceChanged"/>（Desktop 组）：设置里换壁纸、
///     SystemParametersInfo(SPI_SETDESKWALLPAPER) 都会触发，是最快的路径；
///  ② 1.5 秒轮询文件指纹：第三方壁纸工具、组策略下发、幻灯片换图不一定广播，
///     轮询只是读一次文件属性，代价可以忽略；
///  ③ 两次通知之间做 400ms 合并：换壁纸时系统会连发好几条消息，没必要重建好几次。
///
/// 指纹用“路径 + 长度 + 最后写入时间”：Windows 的幻灯片/聚焦写的是 TranscodedWallpaper，
/// 每一轮换图都会重写该文件，三个字段必然变化；静态壁纸只有在真的换图时才变。
/// </summary>
internal sealed class WallpaperWatcher : IDisposable
{
    private const int SPI_GETDESKWALLPAPER = 0x0073;
    private const int MaxPath = 1024;

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;
    private WallpaperStamp _last;
    private DateTime _lastNotify = DateTime.MinValue;
    private bool _disposed;
    private bool _subscribed;

    public WallpaperWatcher(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        _timer.Tick += (_, _) => Poll();
    }

    /// <summary>壁纸（可能）变化。回调发生在 UI 线程。</summary>
    public event Action? Changed;

    /// <summary>当前壁纸路径；纯色桌面或权限受限时返回 null。</summary>
    public static string? GetWallpaperPath()
    {
        try
        {
            var buffer = new System.Text.StringBuilder(MaxPath);
            if (SystemParametersInfo(SPI_GETDESKWALLPAPER, buffer.Capacity, buffer, 0) && buffer.Length > 0)
                return buffer.ToString();
        }
        catch { }
        return null;
    }

    /// <summary>取当前壁纸指纹。文件不存在时路径仍然有效，长度/时间记 0。</summary>
    public static WallpaperStamp Capture()
    {
        var path = GetWallpaperPath() ?? string.Empty;
        if (path.Length > 0)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists) return new WallpaperStamp(path, info.Length, info.LastWriteTimeUtc.Ticks);
            }
            catch { }
        }
        return new WallpaperStamp(path, 0, 0);
    }

    public void Start()
    {
        if (_disposed) return;
        _last = Capture();
        _timer.Start();
        if (_subscribed) return;
        try
        {
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            _subscribed = true;
        }
        catch (Exception ex)
        {
            LogService.Warn($"壁纸变化监听不可用（将只靠轮询）：{ex.GetType().Name}");
        }
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        // 壁纸、主题色、桌面图标设置都归在 Desktop 组；这里只关心“可能换过壁纸”，
        // 具体变没变交给指纹判断，避免无谓重建。
        if (e.Category != UserPreferenceCategory.Desktop) return;
        if (_disposed) return;
        try
        {
            _dispatcher.BeginInvoke(new Action(() => Poll(force: true)));
        }
        catch { }
    }

    /// <summary>
    /// 检查指纹并通知。<paramref name="force"/> = 收到系统通知时立刻比对，
    /// 不再等待轮询周期；两者最终都以指纹为准，不会重复触发。
    /// </summary>
    private void Poll(bool force = false)
    {
        if (_disposed) return;
        var now = Capture();
        if (now.Equals(_last))
        {
            return;
        }

        var since = DateTime.UtcNow - _lastNotify;
        // 最小间隔 120ms：换壁纸时系统会连发几条消息，合并成一次重建；
        // 轮询路径再放宽到 400ms，避免刚好在重建过程中又触发一次。
        if (since < TimeSpan.FromMilliseconds(force ? 120 : 400)) return;

        _last = now;
        _lastNotify = DateTime.UtcNow;
        LogService.Info($"检测到壁纸变化：{Path.GetFileName(now.Path)}，重建大文件夹背景。");
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            LogService.Error("重建壁纸背景失败。", ex);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(int action, int param, System.Text.StringBuilder buffer, int winIni);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        if (!_subscribed) return;
        try { SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged; } catch { }
        _subscribed = false;
    }
}
