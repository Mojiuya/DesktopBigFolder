// 文件：src\DesktopBigFolder\Views\LaunchToastWindow.cs
// 说明：手动启动时的“已在托盘运行”提示浮窗（v1.13.0）。
//
//       为什么需要它：这是一个没有主窗口的托盘程序，双击 exe 之后屏幕上什么都不发生，
//       用户很容易以为“没启动”而反复双击。旧兜底是系统气泡（Shell_NotifyIcon 的 NIF_INFO），
//       但它在“专注助手/通知已关闭”的机器上会被静默吞掉，样式也与程序无关。
//       这里改为自绘一个小窗，落在托盘上方。
//
//       v1.13.0 修订：提示**不会自动消失**，必须由用户点“知道了”或右上角关闭才会收起
//       （用户明确要求：确认式提示，而不是一闪而过的气泡）。

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Native;
using DesktopBigFolder.Services;

namespace DesktopBigFolder.Views;

/// <summary>
/// 启动提示浮窗：常驻到用户确认关闭；点“打开设置”直接弹出托盘菜单。
///
/// 几条硬约束（都和不打扰用户有关）：
///  - 出现时不抢焦点：ShowActivated=false，用户正在打字的窗口不会掉焦点；
///  - 不进 Alt+Tab、不进任务栏：WS_EX_TOOLWINDOW + ShowInTaskbar=false；
///  - 只有一个实例：重复启动时先收掉上一块再显示，不会叠成一摞。
/// 刻意**不加**自动关闭计时器：这类提示如果自己消失，用户没看到就等于没提示。
/// </summary>
internal sealed class LaunchToastWindow : Window
{
    private const double ToastWidth = 376;
    private const double ToastHeight = 176;

    /// <summary>卡片四周留出的透明边距，给投影腾地方（否则投影会被窗口边缘裁掉）。</summary>
    private const double CardMargin = 10;
    private const double ScreenMargin = 14;

    private static LaunchToastWindow? _current;

    private readonly Action? _onOpenMenu;
    private readonly Border _card;

    private LaunchToastWindow(Action? onOpenMenu)
    {
        _onOpenMenu = onOpenMenu;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        // 出现时不激活；用户点按钮时才会正常激活这块小窗（否则按钮点不动）。
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = ToastWidth;
        Height = ToastHeight;

        _card = new Border
        {
            Margin = new Thickness(CardMargin),
            CornerRadius = new CornerRadius(14),
            Background = Resource("MenuBackgroundBrush", Color.FromRgb(0x1F, 0x1F, 0x1F)),
            BorderBrush = Resource("PanelBorderBrush", Color.FromRgb(0x3A, 0x3A, 0x3A)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 14, 16, 12),
            // 一点点投影让它从壁纸上“浮”起来，否则浅色壁纸上几乎看不出边界。
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 18,
                ShadowDepth = 3,
                Direction = 270,
                Opacity = 0.35
            },
            Child = BuildContent()
        };

        Content = _card;

        SourceInitialized += (_, _) =>
        {
            try
            {
                var handle = new WindowInteropHelper(this).Handle;
                // 不进 Alt+Tab、不在任务栏留按钮。刻意不加 WS_EX_NOACTIVATE：
                // 这块窗需要真正接收按钮点击，交给 WPF 正常处理更稳。
                NativeMethods.AddExtendedStyle(handle, NativeMethods.WS_EX_TOOLWINDOW);
            }
            catch (Exception ex)
            {
                LogService.Warn($"启动提示窗口样式设置失败：{ex.GetType().Name}");
            }
        };
    }

    /// <summary>
    /// 显示启动提示。已经有一块在显示时先收掉旧的，避免重复启动后叠在一起。
    /// </summary>
    /// <param name="onOpenMenu">点“打开设置”时要执行的动作（打开托盘菜单）。</param>
    public static void ShowToast(Action? onOpenMenu)
    {
        try
        {
            _current?.Close(immediate: true);

            var toast = new LaunchToastWindow(onOpenMenu);
            _current = toast;
            toast.PlaceAboveTray();
            toast.Show();
            toast.PlayIn();
            LogService.Info("启动提示：已在托盘运行，等待用户确认关闭。");
        }
        catch (Exception ex)
        {
            LogService.Warn($"启动提示显示失败：{ex.GetType().Name}");
        }
    }

    /// <summary>关闭当前提示（退出程序、或用户在托盘里关掉该功能时调用）。</summary>
    public static void CloseCurrent()
    {
        try { _current?.Close(immediate: true); } catch { }
        _current = null;
    }

    private FrameworkElement BuildContent()
    {
        var host = new Grid();
        host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---- 标题行：图标 + 标题 + 关闭按钮 ----
        var icon = new Image
        {
            Width = 30,
            Height = 30,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Source = LoadAppIcon()
        };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);

        var title = new TextBlock
        {
            Text = "大文件夹已启动",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            Foreground = Resource("TextPrimaryBrush", Colors.White)
        };

        var close = new TextBlock
        {
            Text = "✕",
            FontSize = 13,
            Margin = new Thickness(4),
            Padding = new Thickness(4),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Cursor = Cursors.Hand,
            ToolTip = "关闭提示",
            Foreground = Resource("TextSecondaryBrush", Color.FromRgb(0xB0, 0xB0, 0xB0))
        };
        close.MouseLeftButtonUp += (_, e) => { e.Handled = true; Close(immediate: false); };
        close.MouseEnter += (_, _) => close.Foreground = Resource("TextPrimaryBrush", Colors.White);
        close.MouseLeave += (_, _) =>
            close.Foreground = Resource("TextSecondaryBrush", Color.FromRgb(0xB0, 0xB0, 0xB0));

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(title, 1);
        Grid.SetColumn(close, 2);
        header.Children.Add(icon);
        header.Children.Add(title);
        header.Children.Add(close);
        Grid.SetRow(header, 0);
        host.Children.Add(header);

        // ---- 说明 ----
        var body = new TextBlock
        {
            Text = "已最小化到右下角托盘运行。右键托盘图标可打开设置；锁定、主题、图标形状都在那里。",
            FontSize = 12,
            Margin = new Thickness(40, 8, 0, 0),
            Foreground = Resource("TextSecondaryBrush", Color.FromRgb(0xC8, 0xC8, 0xC8)),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18
        };
        Grid.SetRow(body, 1);
        host.Children.Add(body);

        // ---- 按钮行 ----
        var open = CreateButton("打开设置", primary: true, onClick: () =>
        {
            try { _onOpenMenu?.Invoke(); }
            catch (Exception ex) { LogService.Warn($"打开托盘菜单失败：{ex.GetType().Name}"); }
            Close(immediate: true);
        });
        var ok = CreateButton("知道了", primary: false, onClick: () => Close(immediate: true));

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(open);
        Grid.SetRow(buttons, 2);
        host.Children.Add(buttons);

        return host;
    }

    /// <summary>提示里的按钮：自绘胶囊，避免为了两个按钮去拉一套 WPF 按钮样式。</summary>
    private Border CreateButton(string text, bool primary, Action onClick)
    {
        var accent = Resource("AccentBrush", Color.FromRgb(0x4C, 0xC2, 0xFF)) as SolidColorBrush;
        var accentColor = accent?.Color ?? Color.FromRgb(0x4C, 0xC2, 0xFF);

        // 主按钮不再用“实心强调色 + 白字”：浅色主题下强调色本身很浅，白字会糊成一片。
        // 改为“强调色淡底 + 主题前景色”，深浅两种主题下对比度都够。
        var normal = primary
            ? Solid(Color.FromArgb(0x2E, accentColor.R, accentColor.G, accentColor.B))
            : Solid(Color.FromArgb(0x14, 0x80, 0x80, 0x80));
        var hover = primary
            ? Solid(Color.FromArgb(0x4A, accentColor.R, accentColor.G, accentColor.B))
            : Solid(Color.FromArgb(0x26, 0x80, 0x80, 0x80));

        var label = new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = Resource("TextPrimaryBrush", Colors.White)
        };

        var button = new Border
        {
            CornerRadius = new CornerRadius(9),
            Background = normal,
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(8, 0, 0, 0),
            Cursor = Cursors.Hand,
            Child = label
        };
        button.MouseEnter += (_, _) => button.Background = hover;
        button.MouseLeave += (_, _) => button.Background = normal;
        button.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
        return button;
    }

    /// <summary>
    /// 落在托盘上方：工作区右下角往里收一点。
    /// 用工作区而不是整屏，任务栏在下方时提示不会压到任务栏图标上。
    /// </summary>
    private void PlaceAboveTray()
    {
        var area = SystemParameters.WorkArea;
        if (area.Width < 200 || area.Height < 200) area = new Rect(0, 0, 1280, 720);
        Left = Math.Max(area.Left, area.Right - ToastWidth - ScreenMargin);
        Top = Math.Max(area.Top, area.Bottom - ToastHeight - ScreenMargin);
    }

    private void PlayIn()
    {
        Opacity = 0;
        _card.RenderTransform = new TranslateTransform(0, 10);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = ease
        });
        if (_card.RenderTransform is TranslateTransform offset)
        {
            offset.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        }
    }

    private void Close(bool immediate)
    {
        if (ReferenceEquals(_current, this)) _current = null;
        if (immediate)
        {
            try { Close(); } catch { }
            return;
        }

        // 手动关闭也留一点淡出，避免“啪”地消失。
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fade.Completed += (_, _) => { try { Close(); } catch { } };
        BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>托盘图标用的是 exe 内嵌的 app.ico，这里取同一个资源，视觉上对得上。</summary>
    private static ImageSource? LoadAppIcon()
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri("pack://application:,,,/Assets/app.ico", UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            LogService.Warn($"启动提示图标加载失败：{ex.GetType().Name}");
            return null;
        }
    }

    private static Brush Resource(string key, Color fallback)
        => Application.Current?.TryFindResource(key) as Brush ?? Solid(fallback);

    private static SolidColorBrush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }
}
