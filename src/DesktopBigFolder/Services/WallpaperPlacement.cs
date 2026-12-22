// 文件：src\DesktopBigFolder\Services\WallpaperPlacement.cs
// 说明：v1.19.0 壁纸「放在哪」的唯一事实来源。
//
//       背景（为什么需要它）：
//         Windows 的“填充”并不是严格的“等比铺满 + 居中裁切”。在超宽屏 + 16:9 原图这类
//         组合下，系统实际放置与数学预测存在固定平移（本机实测 3440×1440 / 3840×2160
//         壁纸，竖直方向约 82 物理像素）。v1.11.0 用“抓一张真实桌面 + 分块配准”求出这个
//         平移，但只补在了展开背景上；卡片的玻璃瓦片仍然按数学居中绘制，于是卡片里的
//         模糊与真实壁纸整体错开 82px（v1.18.1 用户报告的现象）。
//
//       做法：
//         把配准结果提升为全局唯一的一份「放置偏移」，展开背景与卡片瓦片都从
//         Place() 取绘制矩形；偏移本身按「壁纸指纹 + 壁纸样式 + 屏幕几何」缓存，
//         并持久化到配置，启动时直接 Restore，不再每次重新配准。
//
//       线程：全部在 UI 线程（合成用 DrawingVisual / RenderTargetBitmap）。

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Native;

namespace DesktopBigFolder.Services;

/// <summary>壁纸放置校准与绘制矩形计算。</summary>
internal static class WallpaperPlacement
{
    /// <summary>探针帧宽度：与展开背景的合成分辨率上限一致，够配准且足够快。</summary>
    private const int ProbeWidth = 1280;

    /// <summary>校准失败后的重试间隔（桌面被窗口占满时很常见）。</summary>
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

    /// <summary>偏移的合理上限：屏幕短边的 25%。超出必然是误配（例如换壁纸瞬间）。</summary>
    private const double MaxOffsetRatio = 0.25;

    private static double _offsetX;
    private static double _offsetY;
    private static string _stamp = string.Empty;
    private static Rect _bounds = Rect.Empty;
    private static bool _calibrated;
    private static DateTime _lastAttemptUtc = default;
    /// <summary>上次尝试校准时的指纹。换了壁纸就允许立刻重试，不受重试间隔限制。</summary>
    private static string _attemptStamp = string.Empty;

    /// <summary>偏移发生变化（校准确认或换了壁纸/分辨率）。宿主据此刷新卡片与配置。</summary>
    public static event Action? Changed;

    /// <summary>
    /// 当前壁纸在屏幕上的放置偏移（DIP）。仅当校准值与当前屏幕几何匹配时有效；
    /// 否则返回 (0,0)，即按“等比铺满 + 居中裁切”绘制。
    /// </summary>
    public static Vector OffsetFor(Rect bounds)
        => _calibrated && bounds == _bounds ? new Vector(_offsetX, _offsetY) : default;

    public static double OffsetX => _offsetX;
    public static double OffsetY => _offsetY;
    public static string Stamp => _stamp;

    /// <summary>
    /// 当前屏幕几何下是否已经有一份“可信的校准值”。
    /// 用于宿主决定还要不要继续重试（没有校准值的机器会一直返回 false，
    /// 所以宿主必须限制重试次数，不能无限重跑）。
    /// </summary>
    public static bool HasOffsetFor(Rect bounds)
        => _calibrated && bounds == _bounds;

    /// <summary>启动时从配置恢复，避免每次开程序都重算一次配准。</summary>
    public static void Restore(double offsetX, double offsetY, string stamp, Rect bounds)
    {
        if (!double.IsFinite(offsetX) || !double.IsFinite(offsetY)) return;
        if (!IsPlausible(new Vector(offsetX, offsetY), bounds)) return;
        if (string.IsNullOrEmpty(stamp) || bounds.Width < 64 || bounds.Height < 64) return;

        _offsetX = offsetX;
        _offsetY = offsetY;
        _stamp = stamp;
        _bounds = bounds;
        _calibrated = true;
        _lastAttemptUtc = default;
    }

    /// <summary>
    /// 确保当前壁纸 / 屏幕几何下的偏移已知。stamp 命中就直接返回（启动路径零成本）；
    /// 否则做一次配准，成功则更新并触发 <see cref="Changed"/>。
    /// </summary>
    public static bool Ensure(DisplayGeometry display, IReadOnlyList<Rect>? excludeCards)
    {
        var bounds = display.BoundsDip;
        if (bounds.Width < 64 || bounds.Height < 64) return false;

        string stamp = BuildStamp(bounds, display.DpiScale);
        if (_calibrated && stamp == _stamp && bounds == _bounds) return false;   // 已校准

        // 同一份环境配准失败过就等一会儿再试（桌面常被窗口占满）；
        // 但换了壁纸/分辨率必须立刻重试，否则用户要等满一个间隔才看到对齐。
        if (stamp == _attemptStamp && DateTime.UtcNow - _lastAttemptUtc < RetryInterval)
            return false;
        _attemptStamp = stamp;
        _lastAttemptUtc = DateTime.UtcNow;

        try
        {
            var wallpaper = LoadWallpaper();
            if (wallpaper is null) return false;

            var probe = BuildProbe(bounds, wallpaper);
            if (probe is null) return false;

            var actual = CaptureDesktop(display, out int actualWidth, out int actualHeight);
            if (actual is null) return false;

            int maxShiftX = Math.Max(24, probe.Value.Width / 6);
            int maxShiftY = Math.Max(24, probe.Value.Height / 6);

            var excluded = ScaleRects(excludeCards, bounds, probe.Value.Width, probe.Value.Height);
            var (dx, dy) = WallpaperAlignment.Estimate(
                probe.Value.Pixels, probe.Value.Width, probe.Value.Height,
                actual, actualWidth, actualHeight,
                maxShiftX, maxShiftY, excluded);

            var dip = WallpaperAlignment.ToDip(dx, dy, bounds, probe.Value.Width, probe.Value.Height);
            var offset = new Vector(dip.X, dip.Y);
            if (!IsPlausible(offset, bounds))
            {
                LogService.Warn($"壁纸放置配准结果超出合理范围（{offset.X:0.#},{offset.Y:0.#} DIP），已丢弃。");
                return false;
            }

            // 配准失败（桌面被窗口占满）时 Estimate 返回 (0,0)，与“本来就对齐”无法区分。
            // 只有拿到非零偏移才认为校准完成并写进 stamp；否则保持可重试。
            bool reliable = Math.Abs(offset.X) > 0.5 || Math.Abs(offset.Y) > 0.5;
            _offsetX = offset.X;
            _offsetY = offset.Y;
            if (reliable)
            {
                _stamp = stamp;
                _bounds = bounds;
                _calibrated = true;
                LogService.Info($"壁纸放置校准：probe={probe.Value.Width}×{probe.Value.Height}, " +
                                $"actual={actualWidth}×{actualHeight}, DIP=({offset.X:0.#},{offset.Y:0.#})");
                Changed?.Invoke();
            }
            else
            {
                // 常见于桌面被窗口占满：配准找不到“明显更好”的位置，只能等下一次。
                LogService.Info("壁纸放置校准：未得到可信偏移（桌面可能被窗口占满），稍后重试。");
            }
            return reliable;
        }
        catch (Exception ex)
        {
            LogService.Warn($"壁纸放置校准失败：{ex.GetType().Name}");
            return false;
        }
    }

    /// <summary>
    /// 壁纸在屏幕内的绘制矩形（DIP，原点为屏幕左上角）：等比铺满 + 居中 + 校准偏移。
    /// 这是展开背景与卡片瓦片共用的唯一算法。
    /// </summary>
    public static Rect Place(Rect bounds, double imageWidth, double imageHeight)
        => PlaceWith(bounds, imageWidth, imageHeight, OffsetFor(bounds));

    internal static Rect PlaceWith(Rect bounds, double imageWidth, double imageHeight, Vector offset)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
            return bounds;

        double fill = Math.Max(bounds.Width / imageWidth, bounds.Height / imageHeight);
        double width = imageWidth * fill;
        double height = imageHeight * fill;
        return new Rect(
            (bounds.Width - width) / 2 + offset.X,
            (bounds.Height - height) / 2 + offset.Y,
            width, height);
    }

    /// <summary>偏移是否在合理范围内。公开给自测，用来钉住“误配不得被采纳”。</summary>
    internal static bool IsPlausible(Vector offset, Rect bounds)
    {
        if (!double.IsFinite(offset.X) || !double.IsFinite(offset.Y)) return false;
        if (bounds.Width < 64 || bounds.Height < 64) return false;
        double limit = Math.Min(bounds.Width, bounds.Height) * MaxOffsetRatio;
        return Math.Abs(offset.X) <= limit && Math.Abs(offset.Y) <= limit;
    }

    // ---------------------------------------------------------------------
    // 指纹 / 探针 / 抓屏
    // ---------------------------------------------------------------------

    /// <summary>
    /// 校准结果的适用范围：壁纸文件、Windows 壁纸样式（填充/适应/居中…）、屏幕几何。
    /// 这三者任一变化，系统的实际放置都可能变，必须重新配准。
    /// </summary>
    private static string BuildStamp(Rect bounds, double scale)
    {
        var wallpaper = WallpaperWatcher.Capture();
        int style = ReadWallpaperStyle();
        return $"{wallpaper.Path}|{wallpaper.Length}|{wallpaper.WriteTicks}" +
               $"|{bounds.Width:0}x{bounds.Height:0}@{scale:0.###}|{style}";
    }

    private static int ReadWallpaperStyle()
    {
        try
        {
            object? style = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Control Panel\Desktop", "WallpaperStyle", null);
            object? tile = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Control Panel\Desktop", "TileWallpaper", null);
            return (style is string s ? int.TryParse(s, out var v) ? v : 10 : 10) * 10 +
                   (tile is string t && t == "1" ? 1 : 0);
        }
        catch
        {
            return 100;   // 读不到注册表就只按壁纸指纹判断，不让它挡住校准
        }
    }

    private static BitmapSource? LoadWallpaper()
    {
        try
        {
            var path = WallpaperWatcher.GetWallpaperPath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            // 探针只需要宽高比，解码到 1920 足够且快。
            image.DecodePixelWidth = 1920;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            LogService.Warn($"壁纸放置校准：解码壁纸失败 {ex.GetType().Name}");
            return null;
        }
    }

    /// <summary>按“无偏移”的中心裁切合成一张低分辨率预测帧，供配准使用。</summary>
    private static (byte[] Pixels, int Width, int Height)? BuildProbe(Rect bounds, BitmapSource wallpaper)
    {
        int width = ProbeWidth;
        double scale = width / bounds.Width;
        int height = Math.Max(64, (int)Math.Round(bounds.Height * scale));

        var rect = PlaceWith(bounds, wallpaper.PixelWidth, wallpaper.PixelHeight, default);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.DrawImage(wallpaper, rect);
            dc.Pop();
        }

        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);

        int stride = width * 4;
        var pixels = new byte[stride * height];
        target.CopyPixels(pixels, stride, 0);
        return (pixels, width, height);
    }

    /// <summary>把卡片矩形从 DIP 换算到探针像素，供配准排除（卡片表面也是平滑区，会带偏）。</summary>
    private static List<Rect>? ScaleRects(IReadOnlyList<Rect>? cards, Rect bounds,
        int width, int height)
    {
        if (cards is not { Count: > 0 }) return null;
        var result = new List<Rect>(cards.Count);
        foreach (var card in cards)
        {
            if (card.IsEmpty) continue;
            double x = (card.Left - bounds.Left) / bounds.Width * width;
            double y = (card.Top - bounds.Top) / bounds.Height * height;
            double w = card.Width / bounds.Width * width;
            double h = card.Height / bounds.Height * height;
            if (w > 1 && h > 1) result.Add(new Rect(x, y, w, h));
        }
        return result.Count > 0 ? result : null;
    }

    /// <summary>
    /// 抓“真实桌面”的像素（Progman 的 PrintWindow：只有壁纸和桌面图标，不含其它窗口），
    /// 作为配准基准。PrintWindow 失败或全黑时退回屏幕抓取。
    /// </summary>
    private static byte[]? CaptureDesktop(DisplayGeometry display, out int width, out int height)
    {
        width = 0;
        height = 0;
        IntPtr screenDc = IntPtr.Zero, fullDc = IntPtr.Zero, fullBmp = IntPtr.Zero,
            fullPrev = IntPtr.Zero, outDc = IntPtr.Zero, outBmp = IntPtr.Zero, outPrev = IntPtr.Zero;
        IntPtr previousDpi = IntPtr.Zero;
        try
        {
            // 本进程是 PerMonitorV2，Progman 是 DPI 不感知的传统窗口；在 PMv2 上下文里
            // 创建 DC 再做 PrintWindow 会拿不到内容，因此先切到 DPI 不感知上下文。
            previousDpi = NativeMethods.SetThreadDpiAwarenessContext(
                NativeMethods.DPI_AWARENESS_CONTEXT_UNAWARE);

            var progman = NativeMethods.FindWindow("Progman", null);
            if (progman == IntPtr.Zero) return null;
            if (!NativeMethods.GetWindowRect(progman, out var windowRect) ||
                windowRect.Width < 64 || windowRect.Height < 64) return null;

            double scale = display.DpiScale > 0 ? display.DpiScale : 1;
            width = (int)Math.Round(display.BoundsDip.Width * scale);
            height = (int)Math.Round(display.BoundsDip.Height * scale);
            int offsetX = (int)Math.Round(display.BoundsDip.X * scale) - windowRect.Left;
            int offsetY = (int)Math.Round(display.BoundsDip.Y * scale) - windowRect.Top;
            if (width < 64 || height < 64 || offsetX < 0 || offsetY < 0) return null;
            if (offsetX + width > windowRect.Width || offsetY + height > windowRect.Height) return null;

            screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return null;

            fullDc = NativeMethods.CreateCompatibleDC(screenDc);
            fullBmp = NativeMethods.CreateCompatibleBitmap(screenDc, windowRect.Width, windowRect.Height);
            if (fullDc == IntPtr.Zero || fullBmp == IntPtr.Zero) return null;
            fullPrev = NativeMethods.SelectObject(fullDc, fullBmp);

            // PrintWindow 有时返回 false 但内容已画进 DC（Win11 + DWM 实测），
            // 因此不拿返回值当判据，改看像素是否有效。
            bool printed = NativeMethods.PrintWindow(progman, fullDc, NativeMethods.PW_RENDERFULLCONTENT);

            outDc = NativeMethods.CreateCompatibleDC(screenDc);
            outBmp = NativeMethods.CreateCompatibleBitmap(screenDc, width, height);
            if (outDc == IntPtr.Zero || outBmp == IntPtr.Zero) return null;
            outPrev = NativeMethods.SelectObject(outDc, outBmp);

            if (!NativeMethods.BitBlt(outDc, 0, 0, width, height, fullDc, offsetX, offsetY, NativeMethods.SRCCOPY))
            {
                LogService.Warn("壁纸放置校准：BitBlt 裁剪失败。");
                return null;
            }

            var info = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height,     // 自上而下，与预测帧一致
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };

            var buffer = new byte[width * height * 4];
            int lines = NativeMethods.GetDIBits(outDc, outBmp, 0, (uint)height, buffer,
                ref info, NativeMethods.DIB_RGB_COLORS);
            if (lines == 0 || LooksBlank(buffer))
            {
                // 回退：直接抓屏幕对应区域。会含桌面图标与其它窗口，但配准按块投票，最坏保持原样。
                LogService.Warn($"壁纸放置校准：PrintWindow 结果无效（ret={printed}, lines={lines}, " +
                                $"dpi={(previousDpi != IntPtr.Zero ? "unaware" : "failed")}, " +
                                $"progman=0x{progman:X}, {width}×{height}），改用屏幕抓取。");
                return ScreenCapture.CaptureBgra(
                    (int)Math.Round(display.BoundsDip.X * scale),
                    (int)Math.Round(display.BoundsDip.Y * scale),
                    width, height, out _);
            }
            return buffer;
        }
        catch (Exception ex)
        {
            LogService.Warn($"壁纸放置校准抓取异常：{ex.GetType().Name}");
            return null;
        }
        finally
        {
            if (previousDpi != IntPtr.Zero)
                NativeMethods.SetThreadDpiAwarenessContext(previousDpi);
            if (outDc != IntPtr.Zero && outPrev != IntPtr.Zero) NativeMethods.SelectObject(outDc, outPrev);
            if (outBmp != IntPtr.Zero) NativeMethods.DeleteObject(outBmp);
            if (outDc != IntPtr.Zero) NativeMethods.DeleteDC(outDc);
            if (fullDc != IntPtr.Zero && fullPrev != IntPtr.Zero) NativeMethods.SelectObject(fullDc, fullPrev);
            if (fullBmp != IntPtr.Zero) NativeMethods.DeleteObject(fullBmp);
            if (fullDc != IntPtr.Zero) NativeMethods.DeleteDC(fullDc);
            if (screenDc != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>抓取结果是否几乎全黑（PrintWindow 没画上内容的典型表现）。</summary>
    private static bool LooksBlank(byte[] pixels)
    {
        if (pixels.Length < 16) return true;
        int step = Math.Max(4, (pixels.Length / 4096) / 4 * 4);
        int samples = 0, dark = 0;
        for (int i = 0; i + 3 < pixels.Length; i += step)
        {
            samples++;
            if (pixels[i] < 10 && pixels[i + 1] < 10 && pixels[i + 2] < 10) dark++;
        }
        return samples > 0 && dark >= samples * 0.95;
    }
}
