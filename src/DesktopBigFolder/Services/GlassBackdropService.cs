// 文件：src\DesktopBigFolder\Services\GlassBackdropService.cs
// 说明：v1.14.0 卡片玻璃的“背后模糊瓦片”。
//
//       思路与 wisland 的 ui/glass.py 一致：不做逐窗口实时截屏，
//       而是把壁纸整体缩到约 1/8，做两次模糊，再交给卡片按自身位置取一小块放大。
//       低分辨率放大本身就是磨砂感，成本固定为「一张小图」，与卡片数量无关。
//
//       与展开视图的 BackdropService 分开：那边要的是整屏物理分辨率（要清晰），
//       这里只要 1/8 的柔焦瓦片，生命周期与缓存策略都不同，混用会互相拖累。

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Native;

namespace DesktopBigFolder.Services;

/// <summary>主屏壁纸模糊瓦片。全部在主线程访问，内部只读文件、不写任何东西。</summary>
internal static class GlassBackdropService
{
    /// <summary>瓦片最大宽度：2400 宽的屏幕约 300px，放大 8 倍刚好是磨砂质感。</summary>
    private const int MaxTileWidth = 480;

    /// <summary>缩小倍数；越大越糊、内存越小。</summary>
    private const double Downscale = 8.0;

    /// <summary>
    /// v1.17.0：瓦片模糊半径 = 用户设定的“模糊数值” ÷ 缩小倍数。
    /// 瓦片是 1/8 尺寸，屏幕上的视觉强度要按同一比例折算（16 DIP ≈ 2.0 瓦片像素，
    /// 与改造前写死的 2.2 接近）。
    /// </summary>
    private const double BlurPerDip = 1.0 / Downscale;

    private static BitmapSource? _tile;
    private static Rect _screen;
    private static string _stamp = string.Empty;
    private static bool _tried;
    private static double _tileBlur = -1;
    /// <summary>生成瓦片时用的壁纸放置偏移；变了就要重建。</summary>
    private static Vector _tileOffset;

    /// <summary>壁纸变化时调用；下一次 Get 会重新解码。</summary>
    public static void Invalidate()
    {
        _tile = null;
        _screen = Rect.Empty;
        _stamp = string.Empty;
        _tried = false;
        _tileBlur = -1;
        _tileOffset = default;
    }

    /// <summary>
    /// 取当前主屏的模糊瓦片与它覆盖的屏幕 DIP 矩形。
    ///
    /// v1.17.0：<paramref name="blurDip"/> 来自托盘的「大文件夹模糊数值」（0–30）。
    /// 0 = 关闭模糊：直接返回 null，卡片退成纯色调玻璃（不铺壁纸），
    /// 这样“关闭模糊”在卡片上的含义是确定的，而不是一张被放大糊掉的壁纸。
    /// 壁纸是纯色、权限受限或解码失败时同样返回 null。
    /// </summary>
    public static (BitmapSource Image, Rect Screen)? Get(double blurDip)
    {
        if (!(blurDip > 0.2)) return null;

        var bounds = DisplayGeometry.Primary.BoundsDip;
        if (bounds.Width < 64 || bounds.Height < 64) return null;

        // 模糊强度按步进取整后作缓存键：拖滑块时只在整数档位变化时重建瓦片。
        double tileBlur = Math.Round(blurDip, 0) * BlurPerDip;
        // 壁纸放置偏移也是瓦片内容的一部分：偏移变了必须重绘，否则还是错位的旧图。
        var offset = WallpaperPlacement.OffsetFor(bounds);
        var stamp = Stamp();
        if (!_tried || stamp != _stamp || offset != _tileOffset ||
            Math.Abs(tileBlur - _tileBlur) > 0.001)
        {
            _tried = true;
            _stamp = stamp;
            _tileBlur = tileBlur;
            _tileOffset = offset;
            _tile = Build(bounds, tileBlur);
            _screen = bounds;
        }

        return _tile is null ? null : (_tile, _screen);
    }

    private static string Stamp()
    {
        // 复用壁纸监听的指纹（路径 + 长度 + 写入时间），换图/幻灯片都会变。
        var stamp = WallpaperWatcher.Capture();
        return $"{stamp.Path}|{stamp.Length}|{stamp.WriteTicks}";
    }

    private static BitmapSource? Build(Rect bounds, double tileBlur)
    {
        try
        {
            int tw = Math.Max(48, (int)Math.Min(MaxTileWidth, Math.Round(bounds.Width / Downscale)));
            double scale = tw / bounds.Width;
            int th = Math.Max(32, (int)Math.Round(bounds.Height * scale));

            // v1.20.0：优先取屏幕真实像素。抓到的就是屏幕画面，归一化 Viewbox 取块
            // 天然等于屏幕坐标，不再需要 cover 与偏移推算（那条路已反复证明不可靠）。
            int screenWidth = Math.Max(1, NativeMethods.GetSystemMetrics(0));
            int screenHeight = Math.Max(1, NativeMethods.GetSystemMetrics(1));
            var surface = WallpaperSurface.TryCapture(screenWidth, screenHeight, out string surfaceReason);
            if (surface is not null) return BuildFromSurface(surface, tw, th, tileBlur);

            LogService.Warn($"壁纸层抓取不可用，退回壁纸文件：{surfaceReason}");

            var path = WallpaperWatcher.GetWallpaperPath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            // 解码宽比瓦片大一倍，cover 裁切后放大时不至于先糊一次再糊一次。
            image.DecodePixelWidth = Math.Min(1920, Math.Max(320, tw * 2));
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
            {
                image.StreamSource = stream;
                image.EndInit();
            }
            image.Freeze();

            // v1.19.0：放置矩形统一由 WallpaperPlacement 计算（等比铺满 + 居中 + 校准偏移）。
            // 这是本次修复的核心：卡片此前只用“居中裁切”，漏掉了系统实际放置的平移，
            // 于是卡片里的模糊与真实壁纸整体错开（本机实测竖直方向 82px）。
            var placement = WallpaperPlacement.Place(bounds, image.PixelWidth, image.PixelHeight);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(image, new Rect(
                    placement.X * scale,
                    placement.Y * scale,
                    placement.Width * scale,
                    placement.Height * scale));
            }

            var rtb = new RenderTargetBitmap(tw, th, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();

            int stride = tw * 4;
            var pixels = new byte[stride * th];
            rtb.CopyPixels(pixels, stride, 0);
            // 两次模糊：第一次去掉细节，第二次把过渡拉软（wisland 用两次 3×3 平均）。
            // 强度来自用户设定：数值越大越糊，0 根本不会走到这里（见 Get 的早退）。
            GaussianBlur.Apply(pixels, tw, th, tileBlur);
            GaussianBlur.Apply(pixels, tw, th, tileBlur);

            var result = BitmapSource.Create(tw, th, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
            result.Freeze();
            LogService.Info($"玻璃瓦片已生成：{tw}×{th}（壁纸 {Path.GetFileName(path)}）");
            return result;
        }
        catch (Exception ex)
        {
            LogService.Warn($"玻璃瓦片生成失败，卡片退回纯色调：{ex.GetType().Name}");
            return null;
        }
    }

    /// <summary>
    /// v1.20.0：由壁纸层真实像素直接生成瓦片。
    /// 抓到的图就是整块屏幕，缩到瓦片尺寸即可；不做任何裁切/偏移运算。
    /// </summary>
    private static BitmapSource BuildFromSurface(WallpaperSurface.Capture capture,
        int width, int height, double tileBlur)
    {
        var source = BitmapSource.Create(capture.Width, capture.Height, 96, 96,
            PixelFormats.Bgra32, null, capture.Pixels, capture.Stride);
        source.Freeze();

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawImage(source, new Rect(0, 0, width, height));

        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();

        int stride = width * 4;
        var pixels = new byte[stride * height];
        target.CopyPixels(pixels, stride, 0);
        // 两次模糊与文件路径保持一致：一次去细节，一次拉软过渡。
        GaussianBlur.Apply(pixels, width, height, tileBlur);
        GaussianBlur.Apply(pixels, width, height, tileBlur);

        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32,
            null, pixels, stride);
        result.Freeze();
        LogService.Info($"玻璃瓦片已生成（壁纸层像素）：{width}×{height}");
        return result;
    }
}
