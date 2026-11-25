// 文件：src\DesktopBigFolder\Views\SnapGuideWindow.cs
// 说明：N1 拖动时的细对齐参考线。这是一个不参与鼠标命中、不抢焦点的透明顶层窗口，
// 只在拖动期间显示，释放鼠标立即隐藏；不创建定时器、不持续重绘。

using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using DesktopBigFolder.Native;

namespace DesktopBigFolder.Views;

/// <summary>
/// 全工作区透明参考线窗口。WS_EX_TRANSPARENT 保证鼠标事件穿透，
/// 不会干扰卡片拖动、桌面图标或 Explorer。
/// </summary>
internal sealed class SnapGuideWindow : Window, IDisposable
{
    private readonly Canvas _canvas = new();
    private readonly Rectangle _vertical;
    private readonly Rectangle _horizontal;
    private bool _disposed;

    public SnapGuideWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Focusable = false;
        IsHitTestVisible = false;
        Content = _canvas;

        _vertical = new Rectangle { Width = 1, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _horizontal = new Rectangle { Height = 1, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _vertical.SetResourceReference(Shape.FillProperty, "SnapGuideBrush");
        _horizontal.SetResourceReference(Shape.FillProperty, "SnapGuideBrush");
        _canvas.Children.Add(_vertical);
        _canvas.Children.Add(_horizontal);

        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        style |= NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));
    }

    /// <summary>显示/更新参考线；坐标均为屏幕 DIP。</summary>
    public void ShowGuides(double? verticalX, double? horizontalY, Rect workArea)
    {
        if (_disposed) return;
        if (Math.Abs(Left - workArea.Left) > 0.5 || Math.Abs(Top - workArea.Top) > 0.5 ||
            Math.Abs(Width - workArea.Width) > 0.5 || Math.Abs(Height - workArea.Height) > 0.5)
        {
            Left = workArea.Left;
            Top = workArea.Top;
            Width = workArea.Width;
            Height = workArea.Height;
        }

        if (verticalX is double vx)
        {
            _vertical.Height = workArea.Height;
            Canvas.SetLeft(_vertical, Math.Clamp(vx - workArea.Left, 0, workArea.Width - 1));
            Canvas.SetTop(_vertical, 0);
            _vertical.Visibility = Visibility.Visible;
        }
        else
        {
            _vertical.Visibility = Visibility.Collapsed;
        }

        if (horizontalY is double hy)
        {
            _horizontal.Width = workArea.Width;
            Canvas.SetLeft(_horizontal, 0);
            Canvas.SetTop(_horizontal, Math.Clamp(hy - workArea.Top, 0, workArea.Height - 1));
            _horizontal.Visibility = Visibility.Visible;
        }
        else
        {
            _horizontal.Visibility = Visibility.Collapsed;
        }

        if (!IsVisible) Show();
    }

    public void HideGuides()
    {
        if (_disposed) return;
        _vertical.Visibility = Visibility.Collapsed;
        _horizontal.Visibility = Visibility.Collapsed;
        if (IsVisible) Hide();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Hide(); } catch { }
        try { Close(); } catch { }
    }
}
