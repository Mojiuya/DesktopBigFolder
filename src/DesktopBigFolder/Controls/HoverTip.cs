// 文件：src\DesktopBigFolder\Controls\HoverTip.cs
// 说明：v1.16.2 共享悬停提示窗——全程序只用一个提示窗口，替换每个图标各自的 ToolTip。

using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopBigFolder.Native;

namespace DesktopBigFolder.Controls;

/// <summary>
/// 共享悬停提示。
///
/// 为什么要有它（v1.16.2 实测）：卡片是整窗分层的 HwndSource，给 9 个瓦片各挂一个 ToolTip 时，
/// WPF 会为每个元素建一个提示弹窗（自己的 HWND + 表面）。基准测试里 9 个提示各开一次就留下
/// 约 +14.6 MB 且不回落；换成「一个窗口反复复用」后 18 次开关只有 +1.3 MB。
/// 于是这里用**唯一一个**分层窗口自己画提示：文字随悬停目标变化，窗口只移动/改尺寸，
/// 不再按元素创建弹窗，也不再触发 WPF 的 ToolTip 机制。
///
/// 约束：不抢焦点（WS_EX_NOACTIVATE）、点击穿透（WS_EX_TRANSPARENT）、不显示在任务栏
/// （WS_EX_TOOLWINDOW），并且始终压在卡片之上（HWND_TOPMOST）。
/// </summary>
internal static class HoverTip
{
    /// <summary>与系统默认提示一致：悬停 500ms 才出现。</summary>
    public const int ShowDelayMs = 500;

    /// <summary>提示窗口与图标的间距（DIP）。</summary>
    public const double Gap = 8;

    private const double MaxTextWidth = 240;
    private const double FontSizeDip = 12;

    private static HwndSource? _source;
    private static Border? _root;
    private static TextBlock? _text;
    private static DispatcherTimer? _timer;
    private static FrameworkElement? _target;
    private static string _pending = string.Empty;
    private static bool _visible;
    private static bool _topmostApplied;

    /// <summary>悬停进入：延迟 500ms 后显示。<paramref name="text"/> 为空则什么都不做。</summary>
    public static void Schedule(FrameworkElement target, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            Cancel();
            return;
        }

        _target = target;
        _pending = text!;
        _timer ??= new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(ShowDelayMs)
        };
        _timer.Tick -= OnTimerTick;
        _timer.Tick += OnTimerTick;
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>悬停离开 / 目标失效：停计时器并立即收起。</summary>
    public static void Cancel()
    {
        _timer?.Stop();
        _target = null;
        Hide();
    }

    /// <summary>收起提示（不改变延迟状态）。</summary>
    public static void Hide()
    {
        if (!_visible || _source is null) return;
        _visible = false;
        NativeMethods.SetWindowPos(_source.Handle, IntPtr.Zero, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER |
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_HIDEWINDOW);
    }

    /// <summary>退出时释放窗口，避免残留 HWND。</summary>
    public static void Shutdown()
    {
        Cancel();
        try { _source?.Dispose(); } catch { }
        _source = null;
        _root = null;
        _text = null;
        _topmostApplied = false;
    }

    /// <summary>自测 / 基准用：跳过 500ms 延迟，直接按目标位置显示。</summary>
    internal static void ShowImmediate(FrameworkElement target, string text) => Show(target, text);

    private static void OnTimerTick(object? sender, EventArgs e)
    {
        _timer?.Stop();
        if (_target is null) return;
        // 目标已经不在鼠标下（例如 500ms 内移走）就不弹。
        if (!_target.IsMouseOver) return;
        Show(_target, _pending);
    }

    private static void Show(FrameworkElement target, string text)
    {
        var source = EnsureSource();
        if (source is null || _root is null || _text is null) return;

        _text.Text = text;
        _root.Measure(new Size(MaxTextWidth, double.PositiveInfinity));
        Size wanted = _root.DesiredSize;
        if (wanted.Width <= 0 || wanted.Height <= 0) return;

        // 内容尺寸确定后固定下来，窗口尺寸与内容一一对应（避免每帧重新量算）。
        _root.Width = Math.Ceiling(wanted.Width);
        _root.Height = Math.Ceiling(wanted.Height);

        var dpi = VisualTreeHelper.GetDpi(target);
        double scaleX = Math.Max(0.1, dpi.DpiScaleX);
        double scaleY = Math.Max(0.1, dpi.DpiScaleY);

        // 锚点：目标瓦片在屏幕上的物理像素矩形（PointToScreen 本身就是物理像素）。
        var origin = target.PointToScreen(new Point(0, 0));
        var anchor = new Rect(origin.X, origin.Y,
            Math.Max(1, target.ActualWidth * scaleX),
            Math.Max(1, target.ActualHeight * scaleY));

        var tipSize = new Size(_root.Width * scaleX, _root.Height * scaleY);
        var bounds = VirtualScreenPixels(scaleX, scaleY);
        Rect placed = PlaceTip(anchor, tipSize, bounds);

        NativeMethods.SetWindowPos(source.Handle, NativeMethods.HWND_TOPMOST,
            (int)Math.Round(placed.X), (int)Math.Round(placed.Y),
            (int)Math.Round(tipSize.Width), (int)Math.Round(tipSize.Height),
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);

        _visible = true;
        _topmostApplied = true;
    }

    /// <summary>
    /// 提示框落点：默认在图标正下方居中；下方放不下翻到上方；左右夹到屏幕内。
    /// 抽成纯函数便于自测（单位：物理像素）。
    /// </summary>
    public static Rect PlaceTip(Rect anchor, Size tip, Rect bounds)
    {
        const double gap = Gap;
        double x = anchor.X + anchor.Width / 2 - tip.Width / 2;
        double y = anchor.Bottom + gap;

        if (y + tip.Height > bounds.Bottom)
            y = anchor.Top - tip.Height - gap;
        if (y < bounds.Top)
            y = bounds.Top;

        double maxX = bounds.Right - tip.Width;
        if (x > maxX) x = maxX;
        if (x < bounds.Left) x = bounds.Left;

        return new Rect(x, y, tip.Width, tip.Height);
    }

    private static Rect VirtualScreenPixels(double scaleX, double scaleY)
    {
        // SystemParameters 的值是 DIP；换算成物理像素后作为夹取边界。
        var left = SystemParameters.VirtualScreenLeft * scaleX;
        var top = SystemParameters.VirtualScreenTop * scaleY;
        var width = SystemParameters.VirtualScreenWidth * scaleX;
        var height = SystemParameters.VirtualScreenHeight * scaleY;
        if (width < 100 || height < 100)
            return new Rect(0, 0, 1920, 1080);
        return new Rect(left, top, width, height);
    }

    private static HwndSource? EnsureSource()
    {
        if (_source is not null) return _source;

        try
        {
            var parameters = new HwndSourceParameters("DesktopBigFolder.HoverTip")
            {
                WindowStyle = unchecked((int)0x80000000), // WS_POPUP，先不显示
                ExtendedWindowStyle = NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_LAYERED |
                                      NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE,
                PositionX = 0,
                PositionY = 0,
                Width = 1,
                Height = 1,
                UsesPerPixelOpacity = true
            };
            _source = new HwndSource(parameters);
            _source.CompositionTarget.BackgroundColor = Colors.Transparent;

            _text = new TextBlock
            {
                Text = string.Empty,
                FontSize = FontSizeDip,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = MaxTextWidth,
                Foreground = new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF))
            };
            _root = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 5),
                Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x20, 0x21, 0x26)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
                Child = _text
            };
            _source.RootVisual = _root;
            return _source;
        }
        catch (Exception ex)
        {
            Services.LogService.Warn($"共享提示窗创建失败：{ex.GetType().Name}");
            _source = null;
            return null;
        }
    }

    /// <summary>自测用：是否已显示过（窗口是否处于可见态）。</summary>
    public static bool IsVisible => _visible;

    /// <summary>自测用：TOPWMOST 是否已应用过一次。</summary>
    public static bool TopmostApplied => _topmostApplied;
}
