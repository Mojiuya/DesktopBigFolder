// 文件：src\DesktopBigFolder\Controls\ExpandedTile.cs
// 说明：全屏沉浸展开视图里的单个图标。只负责显示、悬停、双击启动、右键菜单与拖动上报；
//       槽位摆放、飞入动效、落点判断与排序提交都由 ExpandedPanelWindow 统一负责。

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Models;

namespace DesktopBigFolder.Controls;

/// <summary>
/// 展开视图的图标瓦片：大图标 + 下方名字，间距与层次贴近参考视频里的桌面文件夹。
///
/// 与卡片里的 <see cref="IconTile"/> 分开实现：两者交互语义不同。
/// 卡片里“拖到卡片外 = 取出大文件夹”；展开视图里拖动首先是**重排**，
/// 只有拖出整个视图才取出。共用同一控件会让两条判据互相纠缠。
/// </summary>
public sealed class ExpandedTile : Border
{
    private readonly IconVisual _visual;
    private readonly TextBlock _label;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly TranslateTransform _offset = new(0, 0);

    private Point _pressPoint;
    private Point _pressScreen;
    private bool _pressed;
    private bool _dragging;
    private bool _finishing;
    private bool _hovered;

    /// <summary>
    /// v1.13.6：上一次“单击启动”的时刻，按系统双击间隔吃掉习惯性双击的第二下，
    /// 避免同一瓦片在一次双击里把程序启动两次（与 IconTile 同一规则）。
    /// </summary>
    private DateTime _lastActivateAt = DateTime.MinValue;

    /// <summary>v1.9.0：当前图标遮罩形状；None = 保留原始轮廓。</summary>
    private IconMask _mask = IconMask.None;

    private static readonly Brush HoverBrush = CreateFrozen(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));

    public ExpandedTile(IconReference item, double iconSize)
    {
        Item = item;
        IconSize = Math.Max(24, iconSize);

        Cursor = Cursors.Hand;
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        CornerRadius = new CornerRadius(22);
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        // v1.16.2：提示改由共享 HoverTip 显示（见 MouseEnter），这里不再挂 WPF ToolTip。

        // 缩放以自身中心为原点、平移量是绝对像素：
        // 因此 t=0 时“瓦片中心 = 卡片里该格中心、尺寸 = 卡片里的图标大小”。
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = new TransformGroup { Children = { _scale, _offset } };

        // v1.10.0：遮罩、主色底与阴影统一交给 IconVisual，和卡片里的图标保持同一套规则。
        _visual = new IconVisual(IconSize);
        _visual.SetFallbackForeground(CreateFrozen(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)));

        _label = new TextBlock
        {
            Text = item.DisplayName,
            // 字号跟着图标大小走：超宽屏上图标更大，13px 会显得字太小。
            FontSize = Math.Clamp(IconSize * 0.115, 12, 19),
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0),
            MaxWidth = IconSize * 2
        };
        _label.Effect = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 6,
            ShadowDepth = 1,
            Direction = 270,
            Opacity = 0.55
        };

        var iconHost = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        iconHost.Children.Add(_visual);

        var column = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        column.Children.Add(iconHost);
        column.Children.Add(_label);
        Child = column;

        ApplyIcon(item.Icon);
        ApplyMask();

        MouseEnter += (_, _) =>
        {
            _hovered = true;
            if (!_dragging) Background = HoverBrush;
            // v1.16.2：展开视图同样改用共享提示，避免几十个图标各建一个提示弹窗。
            HoverTip.Schedule(this, string.IsNullOrWhiteSpace(item.DisplayName)
                ? item.SourcePath
                : item.DisplayName);
        };
        MouseLeave += (_, _) =>
        {
            _hovered = false;
            if (!_dragging) Background = Brushes.Transparent;
            HoverTip.Cancel();
        };

        PreviewMouseLeftButtonDown += OnMouseDown;
        PreviewMouseMove += OnMouseMove;
        PreviewMouseLeftButtonUp += OnMouseUp;
        LostMouseCapture += OnLostMouseCapture;
        MouseRightButtonUp += OnRightButtonUp;
    }

    public IconReference Item { get; }

    /// <summary>图标绘制边长（DIP），由布局计算给出。</summary>
    public double IconSize { get; }

    /// <summary>
    /// v1.9.0：设置图标遮罩。展开视图与卡片用同一个几何实现，
    /// 因此同一图标在“卡片里”和“展开后”是完全相同的形状。
    /// </summary>
    public void SetMask(IconMask mask)
    {
        if (_mask == mask) return;
        _mask = mask;
        ApplyMask();
    }

    private void ApplyMask() => _visual.SetMask(_mask);

    /// <summary>
    /// v1.13.2：展开动画期间的“快速通道”——图标换线性采样、瓦片整体走位图缓存。
    /// 瓦片内部（图标 + 底色 + 阴影 + 名字）只光栅化一次，之后每帧只是把这张纹理
    /// 缩放/平移，代价与图标数量基本脱钩；动画结束后关掉，恢复 HighQuality 与清晰文字。
    /// </summary>
    public void SetFastAnimation(bool fast)
    {
        _visual.SetFastScaling(fast);
        CacheMode = fast ? FastCache : null;
    }

    private static readonly BitmapCache FastCache = CreateFastCache();

    private static BitmapCache CreateFastCache()
    {
        var cache = new BitmapCache(1.0)
        {
            EnableClearType = false,
            SnapsToDevicePixels = false,
            RenderAtScale = 1.0
        };
        return cache;
    }

    /// <summary>锁定大文件夹时置 false：仍可双击打开、右键，但不响应拖动。</summary>
    public bool CanDrag { get; set; } = true;

    public ScaleTransform ScaleTransform => _scale;
    public TranslateTransform OffsetTransform => _offset;

    public event Action<IconReference>? Activated;
    public event Action<IconReference, Point>? ContextMenuRequested;

    /// <summary>越过拖动阈值：面板据此把瓦片提到最上层并显示落点高亮。</summary>
    public event Action<IconReference>? DragStarted;

    /// <summary>拖动中上报屏幕坐标（物理像素）；面板换算成自身坐标后判断落点。</summary>
    public event Action<IconReference, Point>? DragMoved;

    /// <summary>松手：屏幕坐标 + 是否仍落在本窗口内。</summary>
    public event Action<IconReference, Point, bool>? DragDropped;

    /// <summary>拖动被取消（Esc / 捕获丢失）。</summary>
    public event Action<IconReference>? DragCanceled;

    /// <summary>摆放槽位：宽高为单元尺寸，图标与名字在内部垂直居中。</summary>
    public void Place(double left, double top, double width, double height)
    {
        Canvas.SetLeft(this, left);
        Canvas.SetTop(this, top);
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        _label.MaxWidth = Math.Max(48, width - 14);
    }

    /// <summary>清掉平移并停掉动画（动画收尾后调用，避免残留非零变换）。</summary>
    public void ResetOffset()
    {
        _offset.BeginAnimation(TranslateTransform.XProperty, null);
        _offset.BeginAnimation(TranslateTransform.YProperty, null);
        _offset.X = 0;
        _offset.Y = 0;
    }

    /// <summary>拖动中跟随鼠标；平移相对“当前槽位”。</summary>
    public void SetFollowOffset(Vector delta)
    {
        _offset.BeginAnimation(TranslateTransform.XProperty, null);
        _offset.BeginAnimation(TranslateTransform.YProperty, null);
        _offset.X = delta.X;
        _offset.Y = delta.Y;
    }

    /// <summary>
    /// v1.13.0 跨页拖动：翻页后本瓦片的“基准槽位”变了，而跟随位移是按
    /// “当前屏幕点 − 按下时的屏幕点”算的绝对量。把按下点平移同样的量，
    /// 视觉位置就保持不动，后续移动也不会跳——不需要去改位移本身。
    /// </summary>
    /// <param name="deltaDip">基准槽位中心的位移（DIP）。</param>
    public void ShiftDragOrigin(Vector deltaDip)
    {
        if (!_dragging) return;
        _pressScreen = new Point(
            _pressScreen.X + deltaDip.X * GetDpiScaleX(),
            _pressScreen.Y + deltaDip.Y * GetDpiScaleY());
    }

    public void SetDraggingVisual(bool dragging)
    {
        Panel.SetZIndex(this, dragging ? 500 : 0);
        Opacity = dragging ? 0.96 : 1.0;
        Background = dragging || _hovered ? HoverBrush : Brushes.Transparent;
    }

    public void ApplyIcon(ImageSource? icon)
    {
        _visual.SetIcon(icon as BitmapSource);
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        // v1.13.6：展开视图同样改为单击启动。按下只记录手势（并标记 Handled，
        // 面板据此区分“点图标”和“点空白收起”），启动放到松手且未拖动时执行，
        // 因此视图内拖动排序的手感不变。
        _pressed = true;
        _dragging = false;
        _finishing = false;
        _pressPoint = e.GetPosition(this);
        _pressScreen = PointToScreen(_pressPoint);
        // 标记已处理：面板据此区分“点在图标上”和“点在空白处（收起）”。
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragging)
        {
            UpdateDrag(e);
            return;
        }

        if (!_pressed || !CanDrag || e.LeftButton != MouseButtonState.Pressed) return;
        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _pressed = false;
        _dragging = true;
        try { CaptureMouse(); } catch { }
        SetDraggingVisual(true);
        DragStarted?.Invoke(Item);
        UpdateDrag(e);
    }

    private void UpdateDrag(MouseEventArgs e)
    {
        var screen = PointToScreen(e.GetPosition(this));

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishDrag(screen);
            return;
        }
        if (Keyboard.IsKeyDown(Key.Escape))
        {
            CancelDrag();
            return;
        }

        SetFollowOffset(new Vector(
            (screen.X - _pressScreen.X) / Math.Max(0.1, GetDpiScaleX()),
            (screen.Y - _pressScreen.Y) / Math.Max(0.1, GetDpiScaleY())));
        DragMoved?.Invoke(Item, screen);
    }

    private double GetDpiScaleX()
    {
        try { return VisualTreeHelper.GetDpi(this).DpiScaleX; } catch { return 1; }
    }

    private double GetDpiScaleY()
    {
        try { return VisualTreeHelper.GetDpi(this).DpiScaleY; } catch { return 1; }
    }

    private void FinishDrag(Point screen)
    {
        if (_finishing) return;
        _finishing = true;
        _dragging = false;
        SetDraggingVisual(false);
        if (IsMouseCaptured)
        {
            try { ReleaseMouseCapture(); } catch { }
        }
        DragDropped?.Invoke(Item, screen, IsInsideOwnWindow(screen));
    }

    private void CancelDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        _finishing = true;
        SetDraggingVisual(false);
        if (IsMouseCaptured)
        {
            try { ReleaseMouseCapture(); } catch { }
        }
        DragCanceled?.Invoke(Item);
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_dragging) CancelDrag();
        _pressed = false;
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (_dragging)
        {
            FinishDrag(PointToScreen(e.GetPosition(this)));
            return;
        }

        // v1.13.6：单击启动（规则与卡片上的 IconTile 一致）：
        // 按下过 + 没起拖 + 位移仍在系统拖拽阈值内。
        var release = e.GetPosition(this);
        bool withinClick =
            Math.Abs(release.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(release.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance;
        bool activate = _pressed && withinClick;
        _pressed = false;
        if (!activate) return;

        e.Handled = true;
        // v1.13.6：与卡片图标同一套防抖——面板淡出期间（220ms）第二下仍可能
        // 落在同一瓦片上，按系统双击间隔挡掉，避免双击启动两个实例。
        var now = DateTime.UtcNow;
        if (now - _lastActivateAt < DoubleClickGuard) return;
        _lastActivateAt = now;
        Activated?.Invoke(Item);
    }

    /// <summary>系统双击间隔（毫秒，Win32），用于单击启动的重复触发防抖。</summary>
    private static readonly TimeSpan DoubleClickGuard =
        TimeSpan.FromMilliseconds(Math.Max(120u, Native.NativeMethods.GetDoubleClickTime()));

    private void OnRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        _pressed = false;
        ContextMenuRequested?.Invoke(Item, PointToScreen(e.GetPosition(this)));
        e.Handled = true;
    }

    /// <summary>
    /// 屏幕点是否仍在承载本控件的窗口内。
    /// 这里用的是 HwndSource + GetWindowRect 的物理像素比较（与 IconTile 同源修复）：
    /// 控件在自己的 Window 里，但面板窗口是全屏的，必须按真实窗口矩形判定。
    /// </summary>
    private bool IsInsideOwnWindow(Point screen)
    {
        try
        {
            var window = Window.GetWindow(this);
            if (window is not null)
            {
                var p = window.PointFromScreen(screen);
                return p.X >= 0 && p.Y >= 0 && p.X <= window.ActualWidth && p.Y <= window.ActualHeight;
            }

            if (PresentationSource.FromVisual(this) is not System.Windows.Interop.HwndSource source) return false;
            if (!Native.NativeMethods.GetWindowRect(source.Handle, out var rect)) return false;
            return screen.X >= rect.Left && screen.X <= rect.Right &&
                   screen.Y >= rect.Top && screen.Y <= rect.Bottom;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>面板销毁时解除事件订阅，避免泄漏。</summary>
    public void Detach()
    {
        HoverTip.Cancel();
        Activated = null;
        ContextMenuRequested = null;
        DragStarted = null;
        DragMoved = null;
        DragDropped = null;
        DragCanceled = null;
    }

    private static Brush CreateFrozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }
}
