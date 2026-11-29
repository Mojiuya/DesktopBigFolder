// 文件：src\DesktopBigFolder\Services\GlassPreviewRenderer.cs
// 说明：v1.14.0 液态玻璃的离屏预览器（仅 --glass-preview=<目录> 触发）。
//
//       为什么需要它：玻璃的观感由「壁纸模糊瓦片 + tint + 光泽 + 高光边」共同决定，
//       只跑自测无法判断好看与否，覆盖安装又会打断用户使用。这里用真实壁纸瓦片
//       在内存里合成几张卡片，导出 PNG 供比对与回归，不创建任何窗口、不写配置。

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Controls;
using DesktopBigFolder.Models;

namespace DesktopBigFolder.Services;

internal static class GlassPreviewRenderer
{
    private const int CanvasWidth = 820;
    private const int CanvasHeight = 560;

    /// <summary>渲染深/浅/壁纸三套主题的预览图，写到 <paramref name="directory"/>。</summary>
    public static void Render(string directory, ThemeService theme)
    {
        Directory.CreateDirectory(directory);
        var cases = new[]
        {
            ("light", CardTheme.Light),
            ("dark", CardTheme.Dark),
            ("wallpaper", CardTheme.Wallpaper)
        };

        foreach (var (name, cardTheme) in cases)
        {
            theme.SetCardTheme(cardTheme);
            var bitmap = Compose(theme.Palette);
            Save(bitmap, Path.Combine(directory, $"glass-{name}.png"));
            LogService.Info($"玻璃预览已生成：{name}.png");
        }
    }

    private static BitmapSource Compose(CardPalette palette)
    {
        var root = new Grid
        {
            Width = CanvasWidth,
            Height = CanvasHeight,
            // 预览背景：有壁纸时用真实模糊瓦片铺满（模拟“背后就是桌面”），
            // 纯色桌面时用一块中性蓝灰，至少能看出高光边与阴影。
            Background = new SolidColorBrush(Color.FromRgb(0x2C, 0x4A, 0x66))
        };

        var tile = GlassBackdropService.Get(AppearanceLimits.DefaultPanelBlurRadius);
        if (tile is { } backdrop)
        {
            root.Children.Add(new Image
            {
                Source = backdrop.Image,
                Stretch = Stretch.UniformToFill,
                Width = CanvasWidth,
                Height = CanvasHeight,
                Opacity = 0.95
            });
        }

        // 大卡片：3×3，圆角按 312 短边的标准比例。
        var large = BuildGlassCard(palette, 312, 312, 60, tile);
        large.HorizontalAlignment = HorizontalAlignment.Left;
        large.VerticalAlignment = VerticalAlignment.Top;
        large.Margin = new Thickness(48, 56, 0, 0);
        root.Children.Add(large);

        // 小卡片：2×1，验证不同圆角与不同背景区域的表现。
        var small = BuildGlassCard(palette, 224, 112, 38, tile);
        small.HorizontalAlignment = HorizontalAlignment.Right;
        small.VerticalAlignment = VerticalAlignment.Top;
        small.Margin = new Thickness(0, 96, 56, 0);
        root.Children.Add(small);

        // 悬停态：同一张卡片右侧提亮，方便肉眼对比 hover 反馈。
        var hover = BuildGlassCard(palette, 224, 224, 48, tile, hover: 1.0);
        hover.HorizontalAlignment = HorizontalAlignment.Right;
        hover.VerticalAlignment = VerticalAlignment.Bottom;
        hover.Margin = new Thickness(0, 0, 56, 56);
        root.Children.Add(hover);

        root.Measure(new Size(CanvasWidth, CanvasHeight));
        root.Arrange(new Rect(0, 0, CanvasWidth, CanvasHeight));
        root.UpdateLayout();

        var target = new RenderTargetBitmap(CanvasWidth, CanvasHeight, 96, 96, PixelFormats.Pbgra32);
        target.Render(root);
        target.Freeze();
        return target;
    }

    /// <summary>一张玻璃卡片：玻璃层 + 模拟图标网格（只是视觉占位，不涉及真实条目）。</summary>
    private static Grid BuildGlassCard(CardPalette palette, double width, double height, double radius,
        (BitmapSource Image, Rect Screen)? tile, double hover = 0)
    {
        var host = new Grid { Width = width, Height = height };

        var glass = new GlassSurface { Width = width, Height = height, Radius = radius, Hover = hover };
        glass.SetBrushes(palette.GlassTint, palette.GlassSheen, palette.GlassRim,
            palette.GlassOutline, palette.GlassHover);

        if (tile is { } backdrop)
        {
            glass.Backdrop = backdrop.Image;
            // 预览里让两张卡片取背景的不同区域，模拟“各自透出身后那一片”。
            double fx = Math.Clamp((width > 280 ? 0.10 : 0.55), 0, 0.7);
            double fy = Math.Clamp((height > 200 ? 0.12 : 0.55), 0, 0.7);
            glass.BackdropSource = new Rect(fx, fy, Math.Clamp(width / backdrop.Screen.Width, 0, 0.5),
                Math.Clamp(height / backdrop.Screen.Height, 0, 0.5));
        }
        host.Children.Add(glass);

        // 图标占位：3×3 / 2×1，尺寸与真实卡片同一套节奏（56 图标、12 间距）。
        int cols = width > 260 ? 3 : 2;
        int rows = height > 200 ? 3 : 1;
        double cell = Math.Min(width, height) / Math.Max(rows, cols);
        double icon = cell * 0.56;
        var grid = new Grid { Margin = new Thickness(cell * 0.22) };
        for (int c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition());

        var colors = new[]
        {
            Color.FromRgb(0x3B, 0x82, 0xF6), Color.FromRgb(0x10, 0xB9, 0x81),
            Color.FromRgb(0xF5, 0x9E, 0x0B), Color.FromRgb(0xEF, 0x44, 0x44),
            Color.FromRgb(0x8B, 0x5C, 0xF6), Color.FromRgb(0x06, 0xB6, 0xD4),
            Color.FromRgb(0xEC, 0x48, 0x99), Color.FromRgb(0x84, 0xCC, 0x16),
            Color.FromRgb(0x64, 0x74, 0x8B)
        };
        int index = 0;
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                var block = new Border
                {
                    Width = icon,
                    Height = icon,
                    CornerRadius = new CornerRadius(icon * 0.26),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = new LinearGradientBrush(
                        Lighten(colors[index % colors.Length], 0.18),
                        colors[index % colors.Length], 90)
                };
                Grid.SetRow(block, r);
                Grid.SetColumn(block, c);
                grid.Children.Add(block);
                index++;
            }
        }
        host.Children.Add(grid);
        return host;
    }

    private static Color Lighten(Color color, double amount) => Color.FromRgb(
        (byte)Math.Round(color.R + (255 - color.R) * amount),
        (byte)Math.Round(color.G + (255 - color.G) * amount),
        (byte)Math.Round(color.B + (255 - color.B) * amount));

    private static void Save(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Save(stream);
    }
}
