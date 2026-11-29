// 文件：src\DesktopBigFolder\Controls\IconTile.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Models;
using DesktopBigFolder.Native;
using DesktopBigFolder.Services;
using DesktopBigFolder.Views;

namespace DesktopBigFolder.Controls;

/// <summary>
/// 单个大图标。只负责显示、悬停、双击启动和拖出；
/// 选中/重命名等“文件夹级”交互由 BigFolderCard 负责。
/// </summary>
public sealed class IconTile : Border
{
    /// <summary>v1.10.0：图标视觉（遮罩 + 主色底 + 阴影）统一由它绘制。</summary>
    private readonly IconVisual _visual;
    private readonly TextBlock _name;
    private Point _pressPoint;
    private bool _pressed;
    private bool _dragging;
    private bool _finishing;
    private DpiScale _dragDpi;
    private bool _namesVisible;
    private bool _canDragOut = true;

    /// <summary>
    /// v1.13.6：上一次“单击启动”的时刻。用来吃掉习惯性双击的第二下——
    /// 单击启动后如果用户还按老习惯补了第二下，同一图标在系统双击间隔内
    /// 不再重复启动，避免一次双击开出两个程序实例。
    /// </summary>
    private DateTime _lastActivateAt = DateTime.MinValue;

    /// <summary>v1.9.0：当前图标遮罩形状；None = 保留原始轮廓。</summary>
    private IconMask _mask = IconMask.None;

    /// <summary>悬停底色，来自卡片调色板；主题切换时由 ApplyPalette 更新。</summary>
    private Brush _hoverBrush;


    public IconTile(IconReference item, double tileSize, double iconSize, double cornerRadius)
    {
        Item = item;
        Width = tileSize;
        Height = tileSize;
        // v1.16.1：圆角统一由 GridLayoutCalculator.TileCornerRadius 给值，
        // 与缩略区瓦片、拖动落点框同源——三处不会再各画一个尺寸。
        CornerRadius = new CornerRadius(GridLayoutCalculator.TileCornerRadius(cornerRadius));
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        // v1.16.2：不再给每个瓦片挂 ToolTip。WPF 会为每个元素建一个提示弹窗，
        // 9 个图标悬停一轮就留下十几 MB（见 HoverTip 注释里的基准数字）。
        // 改由全程序唯一的 HoverTip 窗口显示，文字在这里按需取。

        var host = new Grid();
        host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _visual = new IconVisual(iconSize);
        // 主题切换时由 WPF 动态资源自动换色，避免图标回退符号在白色卡片上看不清。
        _visual.SetFallbackForeground(
            (Brush)Application.Current.Resources["CardTextSecondaryBrush"]);

        // 功能 5：大文件夹内图标名字。默认隐藏，保持原视觉；托盘开关打开后
        // 图标略微缩小、名字占用底部一行，避免文字盖住图标。
        _name = new TextBlock
        {
            Text = item.DisplayName,
            FontSize = 10.5,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(2, 1, 2, 2),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        _name.SetResourceReference(TextElement.ForegroundProperty, "CardTextBrush");

        Grid.SetRow(_visual, 0);
        Grid.SetRow(_name, 1);
        host.Children.Add(_visual);
        host.Children.Add(_name);
        Child = host;

        ApplyIcon(item.Icon);
        ApplyMask();
        item.PropertyChanged += OnItemPropertyChanged;

        // 默认值先取全局资源；卡片会把当前主题的调色板通过 ApplyPalette 覆盖进来。
        _hoverBrush = (Brush)Application.Current.Resources["TileHoverBrush"];

        MouseEnter += (_, _) =>
        {
            Background = _hoverBrush;
            HoverTip.Schedule(this, TipText);
        };
        MouseLeave += (_, _) =>
        {
            Background = Brushes.Transparent;
            _pressed = false;
            HoverTip.Cancel();
        };

        PreviewMouseLeftButtonDown += OnMouseDown;
        PreviewMouseMove += OnMouseMove;
        PreviewMouseLeftButtonUp += OnMouseUp;
        LostMouseCapture += OnLostMouseCapture;
        MouseRightButtonUp += OnRightButtonUp;
    }

    public IconReference Item { get; }

    /// <summary>共享提示要显示的文字：优先显示名，空则退回路径。</summary>
    public string TipText => string.IsNullOrWhiteSpace(Item.DisplayName)
        ? Item.SourcePath
        : Item.DisplayName;

    public event Action<IconReference>? Activated;
    public event Action<IconReference, Point>? ContextMenuRequested;

    /// <summary>
    /// 拖动过程中持续上报屏幕坐标（PointToScreen 的物理像素）。
    /// 卡片据此判断“现在悬停在哪一格”，实时显示落点高亮（v1.6.0 需求 2）。
    /// </summary>
    public event Action<IconReference, Point>? DragMoved;

    /// <summary>
    /// 拖动正常结束（松手）。insideOwnWindow=false 表示松手位置在卡片窗口之外，
    /// 由卡片自行决定是“取出”还是重排。
    /// </summary>
    public event Action<IconReference, Point, bool>? DragCompleted;

    /// <summary>拖动被取消（Esc、捕获丢失）：卡片要把落点高亮清掉。</summary>
    public event Action<IconReference>? DragCanceled;

    /// <summary>
    /// 拖出并松手落在本程序窗口之外时触发（v1.14.1：带上屏幕坐标）。
    /// 语义不再只有“取出大文件夹”：App 会先看落点是不是**另一个大文件夹卡片**，
    /// 是则把条目移过去；否则才移回桌面并移除该条目。
    /// </summary>
    public event Action<IconReference, Point>? TakeOutRequested;

    /// <summary>托盘“显示图标名字”开关；只影响文字与图标高度，不改变 B1 格子数量。</summary>
    public void SetNamesVisible(bool visible)
    {
        _namesVisible = visible;
        _name.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        // 名字行约 14–16 DIP；显示名字时把图标缩到 76%，避免压住文字。
        _visual.SetGlyphScale(visible ? 0.76 : 1.0);
    }

    /// <summary>
    /// v1.9.0：设置图标遮罩。只改 <c>OpacityMask</c>，不动布局尺寸，
    /// 因此切换形状不需要重建卡片网格，也不会让图标位置抖动。
    /// </summary>
    public void SetMask(IconMask mask)
    {
        if (_mask == mask) return;
        _mask = mask;
        ApplyMask();
    }

    private void ApplyMask()
    {
        _visual.SetMask(_mask);
    }

    /// <summary>锁定所有大文件夹时禁止拖出；图标仍可双击打开。</summary>
    public void SetCanDragOut(bool canDragOut) => _canDragOut = canDragOut;

    /// <summary>
    /// 应用卡片调色板：图标名字与占位符号的颜色、悬停底色都改为显式画刷。
    /// 卡片位于独立 HwndSource，收不到 Application.Resources 变更通知，
    /// 只能靠这里逐项下发，主题切换才能作用到已存在的图标。
    /// </summary>
    public void ApplyPalette(CardPalette? palette)
    {
        if (palette is null) return;
        _name.Foreground = palette.Text;
        _visual.SetFallbackForeground(palette.TextSecondary);
        _hoverBrush = palette.TileHover;
    }

    /// <summary>主题切换后重新绑定动态资源，确保已存在图标同步换色。</summary>
    public void RefreshTheme()
    {
        if (_hoverBrush is null)
            _hoverBrush = (Brush)Application.Current.Resources["TileHoverBrush"];
        _visual.SetFallbackForeground(
            (Brush)Application.Current.Resources["CardTextSecondaryBrush"]);
        _name.SetResourceReference(TextElement.ForegroundProperty, "CardTextBrush");
    }

    private void OnItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IconReference.Icon) or nameof(IconReference.DisplayName) or nameof(IconReference.SourcePath))
        {
            ApplyIcon(Item.Icon);
            // 提示文字是按需读取的（TipText），改名后不需要再同步一份到此控件。
            _name.Text = Item.DisplayName;
        }
    }

    private void ApplyIcon(ImageSource? icon)
    {
        _visual.SetIcon(icon as BitmapSource);
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        // v1.13.6：启动方式由双击改为单击。按下只记录手势，真正的启动放到 MouseUp：
        // 必须先让拖动有机会发生，否则“按住图标准备拖动排序/拖出”的瞬间
        // 就会把程序拉起来——单击语义与拖动语义只能靠“松手时是否移动过”区分。
        _pressed = true;
        _dragging = false;
        _pressPoint = e.GetPosition(this);
        Focus();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragging)
        {
            UpdateDrag(e);
            return;
        }

        if (!_pressed || !_canDragOut || e.LeftButton != MouseButtonState.Pressed) return;
        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        BeginDrag();
        UpdateDrag(e);
    }

    /// <summary>
    /// 开始“拖出”手势：捕获鼠标 + 显示跟随幽灵窗口。
    /// 这里刻意不调用 OLE 拖放——旧实现把桌面 .lnk 交给资源管理器按“复制”处理，
    /// 拖回桌面时会弹出“源文件名与目标文件名相同”并产生重复副本。
    /// </summary>
    private void BeginDrag()
    {
        _pressed = false;
        _dragging = true;
        _finishing = false;
        _dragDpi = VisualTreeHelper.GetDpi(this);
        try
        {
            // 捕获鼠标后即使指针移出卡片窗口也能继续收到移动/松手事件。
            CaptureMouse();
        }
        catch (Exception ex)
        {
            LogService.Warn($"拖出捕获鼠标失败：{ex.GetType().Name}");
        }
        DragGhostWindow.Begin(Item, PointToScreen(_pressPoint), _dragDpi);
    }

    private void UpdateDrag(MouseEventArgs e)
    {
        var screenPoint = PointToScreen(e.GetPosition(this));

        // 左键已在别处松开（例如捕获丢失）→ 按松手处理，避免幽灵窗口残留。
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishDrag(screenPoint);
            return;
        }

        if (Keyboard.IsKeyDown(Key.Escape))
        {
            CancelDrag();
            return;
        }

        DragGhostWindow.MoveTo(screenPoint, _dragDpi);
        DragMoved?.Invoke(Item, screenPoint);
    }

    /// <summary>松手：落在本窗口之外才算“取出”，落在卡片内交给卡片做重排。</summary>
    private void FinishDrag(Point screenPoint)
    {
        if (_finishing) return;
        _finishing = true;
        _dragging = false;
        DragGhostWindow.End();
        if (IsMouseCaptured)
        {
            try { ReleaseMouseCapture(); } catch { }
        }
        bool inside = IsInsideOwnWindow(screenPoint);
        DragCompleted?.Invoke(Item, screenPoint, inside);
        if (inside) return;
        TakeOutRequested?.Invoke(Item, screenPoint);
    }

    private void CancelDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        DragGhostWindow.End();
        if (IsMouseCaptured)
        {
            try { ReleaseMouseCapture(); } catch { }
        }
        DragCanceled?.Invoke(Item);
    }

    /// <summary>
    /// 判断屏幕点（Physical 像素）是否仍落在承载本图标的窗口矩形内。
    ///
    /// 修复（v1.6.0）：卡片不是 Window，而是挂在独立 HwndSource 上的 UserControl，
    /// 所以 <c>Window.GetWindow(this)</c> 永远返回 null，旧实现会把任何一次拖动都判成
    /// “落在卡片外”，于是卡片内轻微拖动就会被当成“取出大文件夹”。
    /// 这里改为取承载本控件的 HwndSource 句柄，再用 GetWindowRect 比较物理像素矩形。
    /// </summary>
    private bool IsInsideOwnWindow(Point screenPoint)
    {
        try
        {
            if (PresentationSource.FromVisual(this) is not HwndSource source) return false;
            if (!NativeMethods.GetWindowRect(source.Handle, out var rect)) return false;
            return screenPoint.X >= rect.Left && screenPoint.X <= rect.Right &&
                   screenPoint.Y >= rect.Top && screenPoint.Y <= rect.Bottom;
        }
        catch
        {
            return false;
        }
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e) => CancelDrag();

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (_dragging)
        {
            FinishDrag(PointToScreen(e.GetPosition(this)));
            return;
        }

        // v1.13.6：单击启动。三个条件缺一不可：
        // ① 按下过（_pressed，MouseLeave / 捕获丢失会清掉）；
        // ② 没有起拖（拖动排序、拖出）；
        // ③ 松手点与按下点的位移仍小于系统拖拽阈值——锁定状态下不允许起拖，
        //    但“按住拖了一段再松手”也不该算单击。
        var release = e.GetPosition(this);
        bool withinClick =
            Math.Abs(release.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(release.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance;
        bool activate = _pressed && withinClick;
        _pressed = false;
        if (!activate) return;

        e.Handled = true;
        // v1.13.6：防抖。单击已经把程序拉起来了，习惯性双击的第二下落在
        // 系统双击间隔内就不再启动一次；只按“本图标”计时，快速点两个不同
        // 图标仍然各启动各的。
        var now = DateTime.UtcNow;
        if (now - _lastActivateAt < DoubleClickGuard) return;
        _lastActivateAt = now;
        Activated?.Invoke(Item);
    }

    /// <summary>系统双击间隔（毫秒，Win32），用于单击启动的重复触发防抖。</summary>
    private static readonly TimeSpan DoubleClickGuard =
        TimeSpan.FromMilliseconds(Math.Max(120u, NativeMethods.GetDoubleClickTime()));

    private void OnRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        _pressed = false;
        ContextMenuRequested?.Invoke(Item, PointToScreen(e.GetPosition(this)));
        e.Handled = true;
    }

    /// <summary>卡片销毁时解除模型事件，避免事件订阅泄漏（E1）。</summary>
    public void Detach()
    {
        CancelDrag();
        // v1.16.2：卡片重建会销毁瓦片，共享提示必须立刻收掉，否则会留在空处。
        HoverTip.Cancel();
        Item.PropertyChanged -= OnItemPropertyChanged;
        Activated = null;
        ContextMenuRequested = null;
        TakeOutRequested = null;
        DragMoved = null;
        DragCompleted = null;
        DragCanceled = null;
    }
}
