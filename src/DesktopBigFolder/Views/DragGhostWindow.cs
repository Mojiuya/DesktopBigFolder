// 文件：src\DesktopBigFolder\Views\DragGhostWindow.cs
// 说明：拖出大文件夹时的跟随“幽灵”窗口。只做视觉反馈，不参与任何文件操作。

using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using DesktopBigFolder.Models;
using DesktopBigFolder.Native;
using DesktopBigFolder.Services;

namespace DesktopBigFolder.Views;

/// <summary>
/// 拖出表情反馈窗口。
///
/// 为什么不用 OLE 拖放（DragDrop.DoDragDrop + CF_HDROP）：
/// 旧实现把桌面上的 .lnk 当成普通文件交给资源管理器，用户把图标拖回桌面时
/// 等于“把文件复制到它自己所在的目录”，Windows 必然弹出
/// “源文件名与目标文件名相同”的提示，而且还会真的多出一份副本。
/// 现在“拖出”的语义是“取出并还原到桌面”，完全在本进程内完成，
/// 因此改为自绘跟随窗口：鼠标穿透、不抢焦点、不进 Alt+Tab、始终置顶（卡片本身是置底窗口）。
/// </summary>
internal sealed class DragGhostWindow : Window
{
    private const double GhostSize = 92;

    private static DragGhostWindow? _current;

    private readonly Image _image;
    private readonly TextBlock _label;

    private DragGhostWindow(IconReference item)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        IsHitTestVisible = false;
        Width = GhostSize;
        Height = GhostSize;
        Focusable = false;

        _image = new Image
        {
            Width = 42,
            Height = 42,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Source = item.Icon
        };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);

        _label = new TextBlock
        {
            Text = Shorten(item.DisplayName),
            FontSize = 10.5,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Brush)Application.Current.Resources["TextPrimaryBrush"],
            Margin = new Thickness(4, 0, 4, 4),
            VerticalAlignment = VerticalAlignment.Bottom
        };

        var host = new Grid();
        host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_image, 0);
        Grid.SetRow(_label, 1);
        host.Children.Add(_image);
        host.Children.Add(_label);

        Content = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = (Brush)Application.Current.Resources["MenuBackgroundBrush"],
            BorderBrush = (Brush)Application.Current.Resources["PanelBorderBrush"],
            BorderThickness = new Thickness(1),
            Opacity = 0.86,
            Child = host
        };

        SourceInitialized += (_, _) =>
        {
            // 鼠标穿透 + 不激活：否则幽灵窗口会抢走拖拽中的鼠标捕获，导致松手事件丢失。
            var handle = new WindowInteropHelper(this).Handle;
            NativeMethods.AddExtendedStyle(
                handle,
                NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW);
        };
    }

    /// <summary>开始拖动：在鼠标右下方创建幽灵窗口。</summary>
    public static void Begin(IconReference item, Point screenPoint, DpiScale dpi)
    {
        End();
        try
        {
            var ghost = new DragGhostWindow(item);
            _current = ghost;
            ghost.Show();
            MoveTo(screenPoint, dpi);
        }
        catch (Exception ex)
        {
            LogService.Warn($"拖出跟随窗口创建失败：{ex.GetType().Name}");
        }
    }

    /// <summary>跟随鼠标（屏幕物理像素坐标）。</summary>
    public static void MoveTo(Point screenPoint, DpiScale dpi)
    {
        var ghost = _current;
        if (ghost is null) return;
        try
        {
            // Window.Left/Top 使用设备无关单位；屏幕坐标是物理像素，需要按 DPI 换算。
            var scaleX = dpi.DpiScaleX <= 0 ? 1 : dpi.DpiScaleX;
            var scaleY = dpi.DpiScaleY <= 0 ? 1 : dpi.DpiScaleY;
            ghost.Left = screenPoint.X / scaleX + 12;
            ghost.Top = screenPoint.Y / scaleY + 12;
        }
        catch { }
    }

    /// <summary>结束拖动并销毁幽灵窗口。</summary>
    public static void End()
    {
        var ghost = _current;
        _current = null;
        if (ghost is null) return;
        try { ghost.Close(); } catch { }
    }

    /// <summary>名字过长时截断，避免幽灵窗口里的文字挤压图标。</summary>
    private static string Shorten(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        return name.Length <= 12 ? name : name[..11] + "…";
    }
}
