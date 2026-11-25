// 文件：src\DesktopBigFolder\Controls\MiniSlider.cs
// 说明：v1.9.0 的菜单滑块（对齐参考图：圆角轨道 + 强调色已选段 + 白色圆形滑块）。
//       不依赖 WPF Slider 的 ControlTemplate / Track：菜单弹出层里的资源解析与模板部件
//       都容易出“填充缺失”的坑，这里用最朴素的图元自己画，行为确定、外观可控。

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DesktopBigFolder.Controls;

/// <summary>
/// 轻量滑块：只有一个轨道、一段已选填充和一个圆形滑块。
///
/// 交互：
///  - 在任意位置按下即跳到该值（等价于 <c>IsMoveToPointEnabled</c>）；
///  - 按住拖动实时更新，松手结束；
///  - 不响应键盘（托盘菜单里没有键盘焦点，省掉一整套模板状态）。
/// 外观：
///  - 轨道 14 DIP 高、圆角 7；
///  - 已选段用 <see cref="AccentBrush"/>（可外部替换）；
///  - 白色圆形滑块直径 22，带 1px 描边与轻微投影。
/// </summary>
public sealed class MiniSlider : Grid
{
    private const double TrackHeight = 14;
    private const double ThumbSize = 22;

    private readonly Border _track;
    private readonly Border _fill;
    private readonly Ellipse _thumb;
    private double _value;
    private bool _dragging;

    public MiniSlider(double minimum, double maximum, double value)
    {
        Minimum = maximum > minimum ? minimum : 0;
        Maximum = maximum > Minimum ? maximum : Minimum + 1;
        Height = 28;
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        SnapsToDevicePixels = false;

        _track = new Border
        {
            Height = TrackHeight,
            CornerRadius = new CornerRadius(TrackHeight / 2),
            VerticalAlignment = VerticalAlignment.Center,
            Background = TrackBrush
        };

        _fill = new Border
        {
            Height = TrackHeight,
            CornerRadius = new CornerRadius(TrackHeight / 2),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = FillBrush
        };

        _thumb = new Ellipse
        {
            Width = ThumbSize,
            Height = ThumbSize,
            Fill = Brushes.White,
            Stroke = new SolidColorBrush(Color.FromArgb(0x1F, 0, 0, 0)),
            StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 4,
                ShadowDepth = 1,
                Direction = 270,
                Opacity = 0.25
            }
        };

        Children.Add(_track);
        Children.Add(_fill);
        Children.Add(_thumb);

        _value = Math.Clamp(value, Minimum, Maximum);

        SizeChanged += (_, _) => ApplyVisual();
        Loaded += (_, _) => ApplyVisual();

        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
        LostMouseCapture += (_, _) => _dragging = false;
    }

    /// <summary>已选段的颜色；由调用方按强调色设置（菜单弹出层里拿不到动态资源）。</summary>
    public Brush FillBrush { get; set; } = Brushes.DodgerBlue;

    /// <summary>未选部分的底色。</summary>
    public Brush TrackBrush { get; set; } = new SolidColorBrush(Color.FromArgb(0x66, 0x8A, 0x8A, 0x8A));

    public double Minimum { get; }
    public double Maximum { get; }

    /// <summary>当前值。设置时立即刷新外观，但**不**触发 <see cref="ValueChanged"/>。</summary>
    public double Value
    {
        get => _value;
        set
        {
            _value = Math.Clamp(double.IsFinite(value) ? value : Minimum, Minimum, Maximum);
            ApplyVisual();
        }
    }

    /// <summary>用户拖动导致值变化。程序内赋值不会触发，避免初始化时回写配置。</summary>
    public event Action<double>? ValueChanged;

    private double Ratio => Maximum > Minimum ? (_value - Minimum) / (Maximum - Minimum) : 0;

    private void ApplyVisual()
    {
        double width = ActualWidth;
        if (width <= ThumbSize) return;

        _track.Background = TrackBrush;
        _fill.Background = FillBrush;

        double usable = width - ThumbSize;
        double center = Ratio * usable;
        // 填充段从“轨道左端”画到“滑块中心”，右端被滑块盖住，接缝看不见。
        _fill.Width = Math.Max(TrackHeight, center + ThumbSize / 2);
        _thumb.Margin = new Thickness(center, 0, 0, 0);

    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        try { CaptureMouse(); } catch { }
        SetFromPoint(e.GetPosition(this).X);
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || e.LeftButton != MouseButtonState.Pressed) return;
        SetFromPoint(e.GetPosition(this).X);
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragging = false;
        if (IsMouseCaptured)
        {
            try { ReleaseMouseCapture(); } catch { }
        }
    }

    private void SetFromPoint(double x)
    {
        double usable = Math.Max(1, ActualWidth - ThumbSize);
        double ratio = Math.Clamp((x - ThumbSize / 2) / usable, 0, 1);
        double value = Minimum + ratio * (Maximum - Minimum);
        if (Math.Abs(value - _value) < 1e-6) return;
        _value = value;
        ApplyVisual();
        ValueChanged?.Invoke(value);
    }
}
