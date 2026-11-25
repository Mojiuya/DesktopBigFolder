// 文件：src\DesktopBigFolder\Controls\IconVisual.cs
// 说明：一个图标的完整视觉（v1.10.0）：遮罩形状 +（必要时）主色底 + 图标 + 阴影。
//
//       卡片、展开视图、缩略格共用同一份实现，保证同一图标在三个地方的形状、
//       底色与阴影完全一致。布局尺寸由外层决定，这里只负责“在这个方块里怎么画”。

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using DesktopBigFolder.Models;
using DesktopBigFolder.Services;

namespace DesktopBigFolder.Controls;

/// <summary>图标的绘制单元：主色底（可选）+ 遮罩内的图标 + 投影。</summary>
public sealed class IconVisual : Grid
{
    private readonly Path _backdrop;
    private readonly Image _glyph;
    private readonly TextBlock _fallback;

    private IconMask _mask = IconMask.None;
    private BitmapSource? _icon;
    private double _side;
    private double _glyphScale = 1;
    private bool _needsBackdrop;

    /// <param name="side">方块边长（DIP）。</param>
    public IconVisual(double side)
    {
        _side = Math.Max(8, side);
        Width = _side;
        Height = _side;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;

        _backdrop = new Path
        {
            Width = _side,
            Height = _side,
            Stretch = Stretch.Fill,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };

        _glyph = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(_glyph, BitmapScalingMode.HighQuality);

        _fallback = new TextBlock
        {
            Text = "◻",
            FontSize = Math.Max(18, _side * 0.55),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        _fallback.SetResourceReference(TextElement.ForegroundProperty, "CardTextSecondaryBrush");

        Children.Add(_backdrop);
        Children.Add(_glyph);
        Children.Add(_fallback);
        Apply();
    }

    /// <summary>当前图标是否补了主色底（自测与调试用）。</summary>
    public bool HasBackdrop => _needsBackdrop;

    /// <summary>当前主色（无图时为默认色）。</summary>
    public Color DominantColor { get; private set; } = IconToneService.FallbackColor;

    /// <summary>设置方块边长；遮罩几何与阴影半径都随之重算。</summary>
    public void SetSide(double side)
    {
        double value = Math.Max(8, side);
        if (Math.Abs(value - _side) < 0.01) return;
        _side = value;
        Width = _side;
        Height = _side;
        _backdrop.Width = _side;
        _backdrop.Height = _side;
        _fallback.FontSize = Math.Max(18, _side * 0.55);
        Apply();
    }

    public void SetMask(IconMask mask)
    {
        if (_mask == mask) return;
        _mask = mask;
        Apply();
    }

    public void SetIcon(BitmapSource? icon)
    {
        _icon = icon;
        Apply();
    }

    /// <summary>图标相对方块的显示比例（显示图标名字时缩到 0.76，给文字让位）。</summary>
    public void SetGlyphScale(double scale)
    {
        double value = double.IsFinite(scale) ? Math.Clamp(scale, 0.4, 1.4) : 1;
        if (Math.Abs(value - _glyphScale) < 0.001) return;
        _glyphScale = value;
        Apply();
    }

    /// <summary>没有图标时的占位符号颜色（跟随卡片主题）。</summary>
    public void SetFallbackForeground(Brush brush) => _fallback.Foreground = brush;

    /// <summary>
    /// v1.13.2：动画期间切到便宜的采样方式。
    ///
    /// 烘焙出的遮罩位图比显示尺寸大（2 倍超采样），静态时用 HighQuality 缩下来最清晰；
    /// 但 HighQuality（Fant）是逐帧重采样的，20 多个图标一起缩放时会明显掉帧。
    /// 动画期间换成 Linear，配合瓦片级 BitmapCache，画面几乎看不出差别。
    /// </summary>
    public void SetFastScaling(bool fast)
    {
        RenderOptions.SetBitmapScalingMode(_glyph,
            fast ? BitmapScalingMode.Linear : BitmapScalingMode.HighQuality);
    }

    private void Apply()
    {
        var tone = IconToneService.Analyze(_icon, _mask);
        DominantColor = tone.Dominant;
        _needsBackdrop = _icon is not null && tone.NeedsBackdrop;

        // 1) 主色底：直接用遮罩几何填充，于是底色的轮廓与图标的轮廓严丝合缝。
        var geometry = IconMaskGeometry.Build(_mask, _side);
        if (_needsBackdrop && geometry is not null)
        {
            _backdrop.Data = geometry;
            _backdrop.Fill = IconToneService.CreateBackdropBrush(tone.Dominant);
            _backdrop.Visibility = Visibility.Visible;
        }
        else
        {
            _backdrop.Data = null;
            _backdrop.Fill = null;
            _backdrop.Visibility = Visibility.Collapsed;
        }

        // 2) 图标本身：铺满遮罩时原样显示；需要补底时缩到 78%，让底色露出来。
        double glyphSide = _side * _glyphScale * (_needsBackdrop ? IconToneService.BackdropGlyphScale : 1);
        _glyph.Width = glyphSide;
        _glyph.Height = glyphSide;
        // v1.13.2：遮罩改为**一次性烘焙进位图**（见 MaskedIconCache）。
        // 界面里不再挂 OpacityMask，展开动画时就不会每帧重新光栅化遮罩——
        // 这正是“启用图标遮罩后展开变卡”的根因。
        _glyph.Source = MaskedIconCache.Get(_icon, _mask, glyphSide);
        _glyph.Visibility = _icon is null ? Visibility.Collapsed : Visibility.Visible;
        IconMaskGeometry.Apply(_glyph, IconMask.None, glyphSide);

        // 3) 阴影只加在“有底色”的图标上：底色是浅色块，图标压在上面需要一点分离度；
        //    铺满遮罩的图标本身已经顶到边缘，再加投影只会让网格看起来发脏。
        _glyph.Effect = _needsBackdrop
            ? new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = Math.Clamp(_side * 0.10, 3, 14),
                ShadowDepth = Math.Clamp(_side * 0.03, 1, 4),
                Direction = 270,
                Opacity = 0.34
            }
            : null;

        _fallback.Visibility = _icon is null ? Visibility.Visible : Visibility.Collapsed;
    }
}
