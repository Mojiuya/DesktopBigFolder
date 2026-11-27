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

namespace DesktopBigFolder.Services;

/// <summary>主屏壁纸模糊瓦片。全部在主线程访问，内部只读文件、不写任何东西。</summary>
internal static class GlassBackdropService
{
    /// <summary>瓦片最大宽度：2400 宽的屏幕约 300px，放大 8 倍刚好是磨砂质感。</summary>
    private const int MaxTileWidth = 480;

    /// <summary>缩小倍数；越大越糊、内存越小。</summary>
    private const double Downscale = 8.0;

    /// <summary>模糊半径（瓦片像素）。两次叠加，接近 wisland 的两次 3×3 平均。</summary>
    private const double BlurRadius = 2.2;

    private static BitmapSource? _tile;
    private static Rect _screen;
    private static string _stamp = string.Empty;
    private static bool _tried;

    /// <summary>壁纸变化时调用；下一次 Get 会重新解码。</summary>
    public static void Invalidate()
    {
        _tile = null;
        _screen = Rect.Empty;
        _stamp = string.Empty;
        _tried = false;
    }

    /// <summary>
    /// 取当前主屏的模糊瓦片与它覆盖的屏幕 DIP 矩形。
    /// 壁纸是纯色、权限受限或解码失败时返回 null——卡片会退回纯色调玻璃，不影响可用性。
    /// </summary>
    public static (BitmapSource Image, Rect Screen)? Get()
    {
        var bounds = DisplayGeometry.Primary.BoundsDip;
        if (bounds.Width < 64 || bounds.Height < 64) return null;

        var stamp = Stamp();
        if (!_tried || stamp != _stamp)
        {
            _tried = true;
            _stamp = stamp;
            _tile = Build(bounds);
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

    private static BitmapSource? Build(Rect bounds)
    {
        try
        {
            var path = WallpaperWatcher.GetWallpaperPath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

            int tw = Math.Max(48, (int)Math.Min(MaxTileWidth, Math.Round(bounds.Width / Downscale)));
            double scale = tw / bounds.Width;
            int th = Math.Max(32, (int)Math.Round(bounds.Height * scale));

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

            // cover：壁纸按“填满屏幕”缩放并居中裁切，与 Windows 默认的填充模式一致。
            double fill = Math.Max(bounds.Width / image.PixelWidth, bounds.Height / image.PixelHeight);
            double dw = image.PixelWidth * fill;
            double dh = image.PixelHeight * fill;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(image, new Rect(
                    (bounds.Width - dw) / 2 * scale,
                    (bounds.Height - dh) / 2 * scale,
                    dw * scale,
                    dh * scale));
            }

            var rtb = new RenderTargetBitmap(tw, th, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();

            int stride = tw * 4;
            var pixels = new byte[stride * th];
            rtb.CopyPixels(pixels, stride, 0);
            // 两次模糊：第一次去掉细节，第二次把过渡拉软（wisland 用两次 3×3 平均）。
            GaussianBlur.Apply(pixels, tw, th, BlurRadius);
            GaussianBlur.Apply(pixels, tw, th, BlurRadius);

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
}
