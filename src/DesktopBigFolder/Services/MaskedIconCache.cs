// 文件：src\DesktopBigFolder\Services\MaskedIconCache.cs
// 说明：把“图标遮罩”一次性烘焙进位图（v1.13.2）。
//
//       为什么需要它：原来的遮罩是用 OpacityMask + DrawingBrush 实时裁的。
//       静态显示时这点开销看不见，但展开动画要同时缩放 20–36 个图标，
//       WPF 每一帧都得重新光栅化每个图标的遮罩（并叠加 DropShadowEffect），
//       于是“启用图标遮罩”就成了肉眼可见的掉帧来源。
//
//       烘焙思路：用 DrawingVisual 把「图标 + 遮罩」画一次，交给 RenderTargetBitmap 出图，
//       之后界面里只有一张普通位图——动画期间就是纯粹的位图缩放，走 GPU 合成路径。
//       缓存键是「原图标位图 + 形状 + 像素边长」，同一图标在卡片/展开视图/缩略格里复用同一张。

using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Models;

namespace DesktopBigFolder.Services;

/// <summary>图标遮罩烘焙缓存（纯内存，不写磁盘）。</summary>
public static class MaskedIconCache
{
    /// <summary>
    /// 烘焙时的超采样倍数：屏幕可能是 125%/150% 缩放，
    /// 按 2 倍出图后在 1.0–2.0 倍缩放下缩放都清晰，再高就只是白占内存。
    /// </summary>
    private const int Supersample = 2;

    /// <summary>单张烘焙位图的像素上限，防止极端 DPI 下出现巨大的位图。</summary>
    private const int MaxPixels = 256;

    // 以原图标位图为键：同一个图标的所有尺寸/形状变体挂在它名下，
    // 图标被整体丢弃时（ConditionalWeakTable 语义）缓存也跟着回收，无需手工清理。
    private static readonly ConditionalWeakTable<BitmapSource, Dictionary<(IconMask Mask, int Pixels), BitmapSource>>
        Store = new();

    /// <summary>烘焙次数与命中次数，自测/诊断用。</summary>
    public static int Baked { get; private set; }
    public static int Hits { get; private set; }

    /// <summary>
    /// 取“已按遮罩裁好”的位图。
    /// <paramref name="dipSide"/> 为空或形状为 None 时直接返回原图（不做任何处理）。
    /// </summary>
    public static BitmapSource? Get(BitmapSource? icon, IconMask mask, double dipSide)
    {
        if (icon is null) return null;
        if (mask == IconMask.None) return icon;
        if (!double.IsFinite(dipSide) || dipSide < 1) return icon;

        int pixels = Math.Clamp((int)Math.Round(dipSide * Supersample), 16, MaxPixels);
        var map = Store.GetOrCreateValue(icon);
        var key = (mask, pixels);
        if (map.TryGetValue(key, out var cached))
        {
            Hits++;
            return cached;
        }

        var baked = Bake(icon, mask, pixels);
        map[key] = baked;
        Baked++;
        return baked;
    }

    /// <summary>清空缓存（切换遮罩形状后调用，避免旧形状常驻内存）。</summary>
    public static void Reset()
    {
        Store.Clear();
        Baked = 0;
        Hits = 0;
    }

    /// <summary>
    /// 真正出图：先把遮罩作为 OpacityMask 推到绘图上下文里，再画图标，一次成型。
    /// 生成的位图是「已经裁好的」，因此界面里不再需要任何实时遮罩。
    /// </summary>
    private static BitmapSource Bake(BitmapSource icon, IconMask mask, int pixels)
    {
        var geometry = IconMaskGeometry.Build(mask, pixels);
        if (geometry is null) return icon;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var brush = new DrawingBrush(new GeometryDrawing(Brushes.White, null, geometry))
            {
                Stretch = Stretch.Fill,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, Math.Max(1, geometry.Bounds.Width), Math.Max(1, geometry.Bounds.Height)),
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, pixels, pixels)
            };
            if (brush.CanFreeze) brush.Freeze();

            dc.PushOpacityMask(brush);
            dc.DrawImage(icon, new Rect(0, 0, pixels, pixels));
            dc.Pop();
        }

        var target = new RenderTargetBitmap(pixels, pixels, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }
}
