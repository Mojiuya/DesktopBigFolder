// 文件：src\DesktopBigFolder\Services\ThumbnailPreviewRenderer.cs
// 说明：v1.16.1 缩略区瓦片的离屏对比图（仅 --thumb-preview=<png> 触发）。
//
//       为什么需要它：v1.16.0 的「缩略区高亮比普通图标小一大圈」只能靠肉眼在图上看出来，
//       自测只能钉住数字。这里把「普通态 / 悬停态」两块瓦片画在同一张图上，
//       用真实控件、真实度量渲染，不创建窗口、不读配置，方便回归比对。

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Controls;
using DesktopBigFolder.Models;

namespace DesktopBigFolder.Services;

internal static class ThumbnailPreviewRenderer
{
    private const int Width = 420;
    private const int Height = 230;

    public static void Render(string file)
    {
        var metrics = CardMetrics.Calculate(3, 3, new Rect(0, 0, 1920, 1080), false);
        var icons = new List<BitmapSource?>
        {
            MakeIcon(Color.FromRgb(0x26, 0x8B, 0x8B)),
            MakeIcon(Color.FromRgb(0xB4, 0x8A, 0x6A)),
            MakeIcon(Color.FromRgb(0x2F, 0x6F, 0xD8)),
            MakeIcon(Color.FromRgb(0xC0, 0x55, 0x3A))
        };
        var hover = new SolidColorBrush(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
        hover.Freeze();

        var root = new Grid
        {
            Width = Width,
            Height = Height,
            Background = new SolidColorBrush(Color.FromRgb(0x30, 0x4A, 0x63))
        };

        var normal = new ThumbnailGroupTile(icons, metrics, IconMask.Rounded, hover, null)
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(48, 0, 0, 0)
        };
        var hovered = new ThumbnailGroupTile(icons, metrics, IconMask.Rounded, hover, null)
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 48, 0)
        };
        hovered.SetHovered(true);
        root.Children.Add(normal);
        root.Children.Add(hovered);

        root.Measure(new Size(Width, Height));
        root.Arrange(new Rect(0, 0, Width, Height));
        root.UpdateLayout();

        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new FileStream(file, FileMode.Create, FileAccess.Write);
        encoder.Save(stream);
        LogService.Info($"缩略区对比图已生成：{file}（瓦片 {normal.Width:0.##}，" +
                        $"圆角 {normal.CornerRadius.TopLeft:0.##}）");
    }

    private static BitmapSource MakeIcon(Color color)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            dc.DrawRoundedRectangle(brush, null, new Rect(0, 0, 64, 64), 14, 14);
        }
        var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
