// 文件：src\DesktopBigFolder\Models\IconMask.cs
// 说明：图标遮罩（v1.9.0）。把每个图标裁成同一种形状，桌面上看起来整齐划一。
//       只做几何裁剪，不修改、不重绘原始图标位图，也不写入任何文件。

using System.Windows;
using System.Windows.Media;

namespace DesktopBigFolder.Models;

/// <summary>
/// 图标遮罩形状（v1.9.0）。
///
/// 取值顺序即托盘菜单里的展示顺序，与参考图的 5 个形状一一对应：
/// 圆角方形 → 小圆角方形 → 叶形（一角近直角）→ 超椭圆 → 圆形。
/// <see cref="None"/> 表示不裁剪，保留图标原本的透明外轮廓。
/// </summary>
public enum IconMask
{
    /// <summary>不遮罩：图标保持原样（默认，升级后视觉不变）。</summary>
    None = 0,

    /// <summary>圆角方形：四角同半径，约短边的 26%。</summary>
    Rounded = 1,

    /// <summary>小圆角方形：接近方形，只把尖角磨掉一点。</summary>
    Square = 2,

    /// <summary>叶形：三个角大圆角、右下角接近直角（参考图第 3 个）。</summary>
    Leaf = 3,

    /// <summary>超椭圆（squircle）：介于方形与圆形之间，曲面过渡更连续。</summary>
    Squircle = 4,

    /// <summary>圆形。</summary>
    Circle = 5
}

/// <summary>
/// 遮罩几何的唯一实现：卡片、展开视图、托盘菜单预览共用，
/// 保证“菜单里选的形状”与“图标上看到的形状”完全一致。
///
/// 所有几何都在 <c>0..size</c> 的方框内生成并 Freeze，可以跨线程/跨窗口复用；
/// 同尺寸同形状的结果会被缓存，重建卡片网格时不再重复构造路径。
/// </summary>
public static class IconMaskGeometry
{
    /// <summary>菜单里可选的形状（不含 <see cref="IconMask.None"/>），顺序即展示顺序。</summary>
    public static readonly IconMask[] Shapes =
    {
        IconMask.Rounded, IconMask.Square, IconMask.Leaf, IconMask.Squircle, IconMask.Circle
    };

    private static readonly Dictionary<(IconMask Mask, int Size), Geometry> Cache = new();

    /// <summary>形状的中文名（托盘菜单与日志用）。</summary>
    public static string DisplayName(IconMask mask) => mask switch
    {
        IconMask.Rounded => "圆角方形",
        IconMask.Square => "小圆角方形",
        IconMask.Leaf => "叶形",
        IconMask.Squircle => "超椭圆",
        IconMask.Circle => "圆形",
        _ => "无（原始图标）"
    };

    /// <summary>
    /// 生成遮罩几何。size 会被四舍五入到整像素后缓存——图标尺寸来自布局计算，
    /// 同一屏上与同一缩放比下取值稳定，不会造成缓存无限增长。
    /// </summary>
    /// <param name="mask">形状；<see cref="IconMask.None"/> 返回 null。</param>
    /// <param name="size">方框边长（DIP）。小于 8 时按 8 处理，避免退化成空几何。</param>
    public static Geometry? Build(IconMask mask, double size)
    {
        if (mask == IconMask.None) return null;
        double side = double.IsFinite(size) ? Math.Max(8, size) : 32;
        int key = (int)Math.Round(side * 4);
        var cacheKey = (mask, key);
        if (Cache.TryGetValue(cacheKey, out var cached)) return cached;

        double s = key / 4.0;
        Geometry geometry = mask switch
        {
            // 圆形直接用“半径 = 边长一半”的圆角矩形：四个 90° 圆弧拼起来就是正圆，
            // 与其它形状走同一个构造器，避免几何类型不同带来的渲染差异。
            IconMask.Circle => RoundedRect(s, s / 2, s / 2, s / 2, s / 2),
            IconMask.Rounded => RoundedRect(s, s * 0.26, s * 0.26, s * 0.26, s * 0.26),
            IconMask.Square => RoundedRect(s, s * 0.10, s * 0.10, s * 0.10, s * 0.10),
            IconMask.Leaf => RoundedRect(s, s * 0.48, s * 0.48, s * 0.04, s * 0.48),
            IconMask.Squircle => Superellipse(s, 4.0),
            _ => RoundedRect(s, s * 0.26, s * 0.26, s * 0.26, s * 0.26)
        };

        if (geometry.CanFreeze) geometry.Freeze();
        Cache[cacheKey] = geometry;
        return geometry;
    }

    /// <summary>
    /// 该形状占外接正方形的面积比例（v1.10.0）。
    ///
    /// 用途：判断“图标有没有填满遮罩”时，必须先按形状面积归一——
    /// 圆形只占方框的 78.5%，一个正好铺满的圆形图标如果不归一，就会被误判成
    /// “只填了 78%”而反复补上一块多余的底色。
    ///
    /// 计算方式：每个圆角丢掉 r²(1-π/4) 的面积，四角累加即可；
    /// 圆 = 四角 r=0.5，结果正好是 π/4。
    /// </summary>
    public static double FillRatio(IconMask mask)
    {
        const double CornerLoss = 1 - Math.PI / 4;   // ≈ 0.2146
        double Ratio(params double[] radii)
        {
            double loss = 0;
            foreach (var r in radii) loss += CornerLoss * r * r;
            return Math.Clamp(1 - loss, 0.2, 1);
        }

        return mask switch
        {
            IconMask.None => 1,
            IconMask.Circle => Ratio(0.5, 0.5, 0.5, 0.5),
            IconMask.Squircle => 0.86,
            IconMask.Rounded => Ratio(0.26, 0.26, 0.26, 0.26),
            IconMask.Square => Ratio(0.10, 0.10, 0.10, 0.10),
            IconMask.Leaf => Ratio(0.48, 0.48, 0.48, 0.04),
            _ => 0.94
        };
    }

    /// <summary>
    /// 把遮罩应用到一张图标的显示元素上。
    ///
    /// 用 <c>OpacityMask</c> 而不是 <c>Clip</c>：OpacityMask 按 alpha 合成，
    /// 边缘有一像素抗锯齿过渡，图标边看起来是“圆润”的而不是锯齿状；
    /// 同时不影响布局与命中测试（图标尺寸、网格位置都不变）。
    /// </summary>
    public static void Apply(UIElement element, IconMask mask, double size)
    {
        if (element is null) return;
        var geometry = Build(mask, size);
        if (geometry is null)
        {
            element.OpacityMask = null;
            return;
        }

        var drawing = new GeometryDrawing(Brushes.White, null, geometry);
        var brush = new DrawingBrush(drawing)
        {
            Stretch = Stretch.Fill,
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, geometry.Bounds.Width, geometry.Bounds.Height),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, Math.Max(1, size), Math.Max(1, size))
        };
        if (brush.CanFreeze) brush.Freeze();
        element.OpacityMask = brush;
    }

    // ---------------------------------------------------------------------
    // 几何构造
    // ---------------------------------------------------------------------

    /// <summary>
    /// 四角可分别设定半径的圆角矩形。半径按“不超过短边一半”收敛，
    /// 保证 0.48 这种接近半圆的取值不会把形状算成自交。
    /// </summary>
    public static Geometry RoundedRect(double width, double topLeft, double topRight, double bottomRight, double bottomLeft)
    {
        double limit = Math.Max(0, Math.Min(width, width) / 2);
        double tl = Math.Clamp(topLeft, 0, limit);
        double tr = Math.Clamp(topRight, 0, limit);
        double br = Math.Clamp(bottomRight, 0, limit);
        double bl = Math.Clamp(bottomLeft, 0, limit);

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(tl, 0), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(width - tr, 0), true, false);
            if (tr > 0)
                ctx.ArcTo(new Point(width, tr), new Size(tr, tr), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(width, width - br), true, false);
            if (br > 0)
                ctx.ArcTo(new Point(width - br, width), new Size(br, br), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(bl, width), true, false);
            if (bl > 0)
                ctx.ArcTo(new Point(0, width - bl), new Size(bl, bl), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(0, tl), true, false);
            if (tl > 0)
                ctx.ArcTo(new Point(tl, 0), new Size(tl, tl), 0, false, SweepDirection.Clockwise, true, false);
        }
        return geometry;
    }

    /// <summary>
    /// 超椭圆 |x|^n + |y|^n = 1（n &gt; 2）。用参数采样后连成折线，
    /// 采样点固定 72 个/整圈：在 32–96 DIP 的图标上肉眼看不出多边形边。
    /// </summary>
    public static Geometry Superellipse(double size, double exponent)
    {
        double n = exponent < 2.2 ? 2.2 : exponent;
        double a = size / 2;
        const int steps = 72;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            for (int i = 0; i <= steps; i++)
            {
                double t = i * 2 * Math.PI / steps;
                double cos = Math.Cos(t);
                double sin = Math.Sin(t);
                // 参数方程：以 (cos t)^(2/n)、sign 保持象限，得到 n 次超椭圆。
                double x = a + a * Math.Sign(cos) * Math.Pow(Math.Abs(cos), 2 / n);
                double y = a + a * Math.Sign(sin) * Math.Pow(Math.Abs(sin), 2 / n);
                var point = new Point(x, y);
                if (i == 0) ctx.BeginFigure(point, isFilled: true, isClosed: true);
                else ctx.LineTo(point, true, false);
            }
            ctx.Close();
        }
        return geometry;
    }
}
