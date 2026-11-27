// 文件：src\DesktopBigFolder\Controls\GlassSurface.cs
// 说明：v1.14.0 液态毛玻璃表面。视觉配方参考 wisland（AsamiAkito/wisland）的
//       ui/glass.py + ui/theme.py + ui/island.py：
//         ① 背后画面的模糊纹理（低分辨率放大，天然磨砂）
//         ② tint 色调层（跟随主题/壁纸平均色）
//         ③ 纵向光泽（上亮 → 中透 → 下微亮）
//         ④ 外侧极淡暗线 outline 1.6px
//         ⑤ 内侧高光边 rim 1.0px（上亮下暗的纵向渐变）
//       交互反馈：悬停提亮、按下轻微收缩（与 wisland 的 hover/press 弹簧同义，
//       这里用 WPF 动画驱动，避免引入逐帧定时器）。

using System.Windows;
using System.Windows.Media;

namespace DesktopBigFolder.Controls;

/// <summary>
/// 一块可复用的玻璃表面。只负责“画”，不处理命中测试（默认 IsHitTestVisible=false），
/// 卡片/弹层把它铺在内容下面即可。
/// </summary>
public sealed class GlassSurface : FrameworkElement
{
    /// <summary>圆角半径（DIP），通常与卡片圆角完全一致。</summary>
    public static readonly DependencyProperty RadiusProperty =
        DependencyProperty.Register(nameof(Radius), typeof(double), typeof(GlassSurface),
            new FrameworkPropertyMetadata(24.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>悬停强度 0–1，由宿主用动画驱动。</summary>
    public static readonly DependencyProperty HoverProperty =
        DependencyProperty.Register(nameof(Hover), typeof(double), typeof(GlassSurface),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>按下强度 0–1，由宿主用动画驱动。</summary>
    public static readonly DependencyProperty PressProperty =
        DependencyProperty.Register(nameof(Press), typeof(double), typeof(GlassSurface),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Pen OutlinePen = CreatePen(Color.FromArgb(0x52, 0, 0, 0), 1.6);
    private static readonly Pen RimPen = CreatePen(Color.FromArgb(0x3C, 0xFF, 0xFF, 0xFF), 1.0);

    private ImageSource? _backdrop;
    private Rect _backdropSource = new(0, 0, 1, 1);
    private ImageBrush? _backdropBrush;

    public double Radius
    {
        get => (double)GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    public double Hover
    {
        get => (double)GetValue(HoverProperty);
        set => SetValue(HoverProperty, value);
    }

    public double Press
    {
        get => (double)GetValue(PressProperty);
        set => SetValue(PressProperty, value);
    }

    /// <summary>色调层：半透明纯色或渐变，决定玻璃的“底色”。</summary>
    public Brush? Tint { get; set; }

    /// <summary>纵向光泽：上白 26 → 中 0 → 下白 10 这类三段渐变。</summary>
    public Brush? Sheen { get; set; }

    /// <summary>高光边：上亮下暗的纵向渐变（wisland 的 rim1 → rim2）。</summary>
    public Brush? Rim { get; set; }

    /// <summary>外侧暗线；null 时用内置的极淡黑线。</summary>
    public Brush? Outline { get; set; }

    /// <summary>悬停/按下时叠加的一层薄光。</summary>
    public Brush? HoverVeil { get; set; }

    /// <summary>模糊壁纸瓦片；null 时只画色调（没有壁纸的纯色桌面）。</summary>
    public ImageSource? Backdrop
    {
        get => _backdrop;
        set
        {
            _backdrop = value;
            _backdropBrush = null;
            InvalidateVisual();
        }
    }

    /// <summary>
    /// 本卡片在壁纸瓦片中对应的归一化源矩形（0–1）。
    /// 瓦片是全屏缩略图，每张卡片只取自己那一小块放大——这样所有卡片共享一张位图。
    /// </summary>
    public Rect BackdropSource
    {
        get => _backdropSource;
        set
        {
            if (_backdropSource == value) return;
            _backdropSource = value;
            _backdropBrush = null;
            InvalidateVisual();
        }
    }

    /// <summary>应用一套画刷（主题切换时由卡片一次性下发）。</summary>
    public void SetBrushes(Brush? tint, Brush? sheen, Brush? rim, Brush? outline, Brush? hoverVeil)
    {
        Tint = tint;
        Sheen = sheen;
        Rim = rim;
        Outline = outline;
        HoverVeil = hoverVeil;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 1 || h < 1) return;

        var rect = new Rect(0, 0, w, h);
        double radius = Math.Clamp(Radius, 0, Math.Min(w, h) / 2);
        var geometry = new RectangleGeometry(rect, radius, radius);
        geometry.Freeze();

        // ①–③ 全部裁进圆角：模糊底、色调、光泽、悬停薄光。
        dc.PushClip(geometry);
        if (_backdrop is not null)
            dc.DrawRectangle(BackdropBrush(), null, rect);
        if (Tint is not null)
            dc.DrawRectangle(Tint, null, rect);
        if (Sheen is not null)
            dc.DrawRectangle(Sheen, null, rect);

        // 交互反馈：悬停最多 +18% 白，按下再补 10%；用同一个薄光层叠加，
        // 不改变 tint 的色相，因此深浅主题都成立。
        double veil = Math.Clamp(Hover * 0.18 + Press * 0.10, 0, 0.30);
        if (veil > 0.002)
        {
            var brush = HoverVeil ?? DefaultVeil();
            if (brush is SolidColorBrush solid)
            {
                var color = solid.Color;
                color.A = (byte)Math.Round(Math.Clamp(color.A * veil / 0.18, 0, 255));
                var tinted = new SolidColorBrush(color);
                tinted.Freeze();
                dc.DrawRectangle(tinted, null, rect);
            }
            else
            {
                dc.DrawRectangle(brush, null, rect);
            }
        }
        dc.Pop();

        // ④⑤ 描边沿几何边界：外暗线在外、内高光在内，形成 wisland 的“玻璃边缘”。
        var outline = Outline is null ? OutlinePen : CreatePenFrom(Outline, 1.6);
        var rim = Rim is null ? RimPen : CreatePenFrom(Rim, 1.0);
        dc.DrawGeometry(null, outline, geometry);
        dc.DrawGeometry(null, rim, geometry);
    }

    private ImageBrush BackdropBrush()
    {
        if (_backdropBrush is not null) return _backdropBrush;
        _backdropBrush = new ImageBrush(_backdrop)
        {
            Stretch = Stretch.Fill,
            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
            Viewbox = _backdropSource
        };
        if (_backdropBrush.CanFreeze) _backdropBrush.Freeze();
        return _backdropBrush;
    }

    public GlassSurface()
    {
        // 低分辨率瓦片放大：线性采样足够，HighQuality 每帧重采样更贵。
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
    }

    private static Brush DefaultVeil()
    {
        var brush = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
        brush.Freeze();
        return brush;
    }

    private static Pen CreatePen(Color color, double thickness)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    private static Pen CreatePenFrom(Brush brush, double thickness)
    {
        // 渐变画刷（rim）共享同一个实例，避免每帧复制；Pen 本身冻结后可跨帧复用。
        var pen = new Pen(brush, thickness);
        if (pen.CanFreeze) pen.Freeze();
        return pen;
    }
}
