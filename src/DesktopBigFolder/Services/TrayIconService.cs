// 文件：src\DesktopBigFolder\Services\TrayIconService.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopBigFolder.Controls;
using DesktopBigFolder.Models;
using DesktopBigFolder.Native;
using DesktopBigFolder.Services;

namespace DesktopBigFolder.Services;

/// <summary>托盘菜单需要的动态状态。</summary>
internal sealed class TrayMenuState
{
    public bool CardsVisible { get; init; } = true;
    public bool NamesVisible { get; init; } = true;
    public bool ItemNamesVisible { get; init; }
    public bool Locked { get; init; }
    public double NameBackgroundOpacity { get; init; }
    public double NameFontSize { get; init; } = 13;
    public string NameFontFamily { get; init; } = "Segoe UI Variable Text";
    public bool StartWithWindows { get; init; }
    public bool IsDark { get; init; }

    /// <summary>v1.9.0：四种卡片主题之一。</summary>
    public CardTheme Theme { get; init; } = CardTheme.Light;

    /// <summary>v1.18.0：表面形式（纯色 / 静态模糊 / 实时模糊）。</summary>
    public CardStyle Style { get; init; } = CardStyle.StaticBlur;

    /// <summary>v1.18.0：纯色形态的底色不透明度（0–1）。</summary>
    public double CardOpacity { get; init; } = AppearanceLimits.DefaultCardOpacity;

    /// <summary>v1.9.0：图标遮罩形状。</summary>
    public IconMask IconMask { get; init; }

    public bool ShowShadow { get; init; } = true;

    /// <summary>v1.17.0：模糊数值（DIP，0–30 整数），同时作用于卡片磨砂与展开背景；0 = 关闭。</summary>
    public double PanelBlurRadius { get; init; } = AppearanceLimits.DefaultPanelBlurRadius;

    /// <summary>v1.17.0：是否关闭所有动效。</summary>
    public bool DisableAnimations { get; init; }

    /// <summary>v1.8.0：全局圆角缩放（0–1），滑块按标准圆角换算成像素显示。</summary>
    public double CornerRadiusScale { get; init; } = AppearanceLimits.MaxCornerRadiusScale;

    /// <summary>v1.9.0：菜单标题上显示的版本号（由 App 从程序集读取，不写死）。</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>v1.13.0：手动启动时是否弹出托盘提示。</summary>
    public bool ShowLaunchToast { get; init; } = true;
}

/// <summary>
/// 通知区域托盘图标（D1/D2）。自行调用 Shell_NotifyIcon，不引入 WinForms 依赖。
/// Explorer 重启时监听 TaskbarCreated 并重新添加图标。
/// 退出时 NIM_DELETE 并销毁 HICON，避免残留托盘图标。
/// </summary>
internal sealed class TrayIconService : IDisposable
{
    private readonly HwndSource _source;
    private readonly IntPtr _hwnd;
    private readonly uint _taskbarCreated;
    private readonly IntPtr _hicon;
    private readonly bool _ownsIcon;
    private readonly ThemeService _theme;
    private ContextMenu? _menu;
    private bool _added;
    /// <summary>通知区域图标编号。正常为 <see cref="DefaultIconId"/>；撞上残留注册时换号。</summary>
    private uint _iconId = DefaultIconId;
    private const uint DefaultIconId = 1;
    private bool _disposed;
    private DispatcherTimer? _menuWatchdog;
    private IntPtr _menuHwnd;
    private DateTime _ignoreMouseUntil;
    private bool _watchdogScheduled;

    // 菜单弹出瞬间的前台窗口。判断“用户是否切到了别的程序”时以它为基线做比较，
    // 而不是直接判断“前台窗口是否属于本进程”——原因见 OnMenuWatchdogTick 的注释。
    private IntPtr _foregroundAtOpen;

    public TrayIconService(string executablePath, ThemeService theme)
    {
        _theme = theme;
        var parameters = new HwndSourceParameters("DesktopBigFolder.Tray")
        {
            WindowStyle = 0,
            ExtendedWindowStyle = NativeMethods.WS_EX_TOOLWINDOW,
            PositionX = 0,
            PositionY = 0,
            Width = 1,
            Height = 1
        };
        _source = new HwndSource(parameters);
        _hwnd = _source.Handle;
        _source.AddHook(WndProc);
        _taskbarCreated = NativeMethods.RegisterWindowMessage("TaskbarCreated");

        (_hicon, _ownsIcon) = LoadAppIcon(executablePath);
        AddOrUpdateIcon();
    }

    public event Action? ExplorerRestarted;
    public event Action? ToggleRequested;
    public event Action? NewFolderRequested;
    public event Action? ToggleNamesRequested;
    public event Action? ToggleItemNamesRequested;
    public event Action? ToggleLockRequested;
    public event Action<double>? NameFontSizeRequested;
    public event Action<string>? NameFontFamilyRequested;
    public event Action<CardTheme>? CardThemeRequested;
    public event Action<CardStyle>? CardStyleRequested;
    public event Action<double>? CardOpacityRequested;
    public event Action<IconMask>? IconMaskRequested;
    public event Action<double>? NameBackgroundOpacityRequested;
    public event Action<double>? PanelBlurRadiusRequested;
    public event Action<double>? CornerRadiusScaleRequested;
    public event Action? ToggleAnimationsRequested;
    public event Action? ToggleShadowRequested;
    public event Action? ToggleStartupRequested;
    public event Action? ToggleLaunchToastRequested;
    public event Action? ExitRequested;

    public Func<TrayMenuState>? StateProvider { get; set; }

    private static (IntPtr Icon, bool Owns) LoadAppIcon(string executablePath)
    {
        try
        {
            var count = NativeMethods.ExtractIconEx(executablePath, 0, out var large, out var small, 1);
            var icon = large != IntPtr.Zero ? large : small;
            if (count > 0 && icon != IntPtr.Zero)
                return (icon, true);
        }
        catch { }

        // 没有 exe 图标资源时使用系统默认应用图标；该句柄为共享资源，不销毁。
        return (NativeMethods.LoadIcon(IntPtr.Zero, NativeMethods.IDI_APPLICATION), false);
    }

    private NativeMethods.NOTIFYICONDATA CreateData()
    {
        return new NativeMethods.NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = _iconId,
            uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP,
            uCallbackMessage = NativeMethods.WM_TRAYICON,
            hIcon = _hicon,
            szTip = "大文件夹 - 桌面图标收纳",
            szInfo = string.Empty,
            szInfoTitle = string.Empty
        };
    }

    private void AddOrUpdateIcon()
    {
        if (_disposed) return;
        var data = CreateData();
        var ok = NativeMethods.Shell_NotifyIcon(
            _added ? NativeMethods.NIM_MODIFY : NativeMethods.NIM_ADD, ref data);
        if (!ok && !_added)
        {
            // 进程被强杀（任务管理器结束任务 / 崩溃）时，Explorer 会残留一条 (hwnd, uID)
            // 注册直到鼠标划过才清理；HWND 数值会被系统复用，于是下次 NIM_ADD 撞上残留项，
            // 表现为 ERROR_ACCESS_DENIED(5)、托盘图标彻底不出现。换一个 uID 重试即可绕开。
            int error = Marshal.GetLastWin32Error();
            uint retryId = _iconId + 1u + (uint)(Environment.ProcessId % 4096);
            data.uID = retryId;
            ok = NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_ADD, ref data);
            if (ok)
            {
                _iconId = retryId;
                LogService.Info($"托盘图标主号（uID={DefaultIconId}）被占用（错误={error}），改用 uID={retryId}。");
            }
            else
            {
                bool tray = NativeMethods.FindWindow("Shell_TrayWnd", null) != IntPtr.Zero;
                LogService.Warn($"托盘图标添加失败（Shell_NotifyIcon），Win32 错误=" +
                                $"{Marshal.GetLastWin32Error()}，任务栏窗口={(tray ? "存在" : "缺失")}。");
            }
        }
        _added = ok;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_TRAYICON)
        {
            var mouseMessage = lParam.ToInt32() & 0xFFFF;
            switch (mouseMessage)
            {
                case NativeMethods.WM_RBUTTONUP:
                    ShowMenu();
                    handled = true;
                    break;
                case NativeMethods.WM_LBUTTONDBLCLK:
                    ToggleRequested?.Invoke();
                    handled = true;
                    break;
            }
        }
        else if (_taskbarCreated != 0 && msg == (int)_taskbarCreated)
        {
            _added = false;
            AddOrUpdateIcon();
            ExplorerRestarted?.Invoke();
            handled = true;
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// 托盘右键：请求弹出菜单。
    ///
    /// 真正的弹出动作被排到下一轮消息循环（见 <see cref="OpenMenuNow"/>），原因是
    /// 托盘图标的 WM_RBUTTONUP 由 Explorer 派发，此刻同步创建 WPF 弹出层有两个隐患：
    ///  ① Explorer 可能还持有鼠标捕获，紧随其后的鼠标消息会让弹出层立刻自动关闭，
    ///     用户看到的就是「菜单闪一下就不见了」；
    ///  ② 前台窗口正从任务栏切到别的窗口，导致“切走了”的判定误命中。
    /// 延后一轮可以同时躲开这两件事，是托盘菜单的常规做法。
    /// </summary>
    private void ShowMenu()
    {
        try
        {
            _source.Dispatcher.BeginInvoke(new Action(OpenMenuNow), DispatcherPriority.Normal);
        }
        catch (Exception ex)
        {
            LogService.Error("显示托盘菜单失败。", ex);
        }
    }

    /// <summary>真正创建并弹出托盘菜单（在 UI 消息循环里执行）。</summary>
    private void OpenMenuNow()
    {
        if (_disposed) return;
        try
        {
            CloseMenu();

            // 记录弹出瞬间的前台窗口，作为“用户是否切到了别的程序”的比较基线。
            // 从托盘图标弹出时前台通常是任务栏（explorer），而菜单本身不抢前台，
            // 所以只能用“相对基线有没有变化”来判断，不能判断“是不是本进程”。
            _foregroundAtOpen = NativeMethods.GetForegroundWindow();

            _menu = BuildMenu(StateProvider?.Invoke() ?? new TrayMenuState { IsDark = _theme.IsDark });
            _menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            _menu.Opened += (_, _) => CaptureMenuWindowAndWatch();
            _menu.Closed += (_, _) => StopMenuWatchdog();
            _menu.IsOpen = true;
        }
        catch (Exception ex)
        {
            LogService.Error("显示托盘菜单失败。", ex);
        }
    }

    /// <summary>
    /// 功能 9：记录菜单 HWND 并启动取消监听。
    /// 菜单可能在 Opened 后下一帧才建立 HwndSource，因此先 BeginInvoke 再读取。
    /// </summary>
    private void CaptureMenuWindowAndWatch()
    {
        if (_disposed || _menu is null) return;
        // 400ms 保护期：右键抬起后按键状态可能还残留一两帧，Explorer 也可能正在把
        // 前台从任务栏切到桌面。这段时间内不做任何“点外面/切走了”的关闭判定。
        _ignoreMouseUntil = DateTime.UtcNow.AddMilliseconds(400);
        Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed || _menu is null || !_menu.IsOpen) return;
            _menuHwnd = PresentationSource.FromVisual(_menu) is HwndSource source
                ? source.Handle
                : IntPtr.Zero;
            StartMenuWatchdog();
        }), DispatcherPriority.Loaded);
    }

    private void StartMenuWatchdog()
    {
        if (_disposed || _watchdogScheduled) return;
        _watchdogScheduled = true;
        _menuWatchdog ??= new DispatcherTimer(DispatcherPriority.Background, _source.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _menuWatchdog.Tick -= OnMenuWatchdogTick;
        _menuWatchdog.Tick += OnMenuWatchdogTick;
        _menuWatchdog.Start();
    }

    private void StopMenuWatchdog()
    {
        _watchdogScheduled = false;
        _menuWatchdog?.Stop();
        _menuHwnd = IntPtr.Zero;
        _foregroundAtOpen = IntPtr.Zero;
    }

    /// <summary>
    /// 功能 9：一般程序菜单的取消逻辑。
    ///  - 前台窗口从“打开菜单时的那一个”切换到**另一个程序的窗口**时，关闭菜单；
    ///  - 鼠标左键或右键在菜单及其子菜单之外按下时，关闭菜单；
    ///  - 点击菜单自身（含子菜单、滑块等本进程弹出窗口）不关闭，交给 WPF 菜单正常处理。
    /// 这里只轮询两个按键与前台窗口，不装全局钩子，不读取其他进程内容。
    ///
    /// 关于前台判定的历史教训（1.4.1 修复）：
    /// WPF 的弹出菜单是 WS_EX_NOACTIVATE 窗口，Show 的时候**不会**成为前台窗口。
    /// 从托盘图标弹出时，前台仍然是任务栏（explorer.exe），属于别的进程。
    /// 如果这里直接判断“前台窗口不是本进程就关菜单”，那么第一个轮询周期（120ms）
    /// 就会把菜单收掉——用户看到的现象就是“右键托盘图标，菜单闪一下就没了”。
    /// 同理，任务栏与桌面（Progman）同属 explorer，用户在这两者间点来点去也不该关菜单。
    /// 因此改为：以打开菜单那一刻的前台窗口为基线，只有“确实切到了另一个程序”才关闭。
    /// 另一个次要修复：忽略期判断原来排在前台判定之后，打开瞬间的保护期形同虚设，现已前置。
    /// </summary>
    private void OnMenuWatchdogTick(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            StopMenuWatchdog();
            return;
        }
        if (_menu is null || !_menu.IsOpen)
        {
            StopMenuWatchdog();
            return;
        }

        // 抓不到菜单窗口句柄时补抓一次（弹出层可能比 Opened 晚一帧才建立 HwndSource）。
        if (_menuHwnd == IntPtr.Zero)
            _menuHwnd = PresentationSource.FromVisual(_menu) is HwndSource source
                ? source.Handle
                : IntPtr.Zero;

        // 打开菜单后的一小段时间内不做任何关闭判定：此时右键可能还处于按下状态，
        // 前台窗口也可能正被 Explorer 从任务栏切换到桌面，都属于“用户还没开始操作”。
        if (DateTime.UtcNow < _ignoreMouseUntil) return;

        if (HasSwitchedToAnotherProgram())
        {
            LogService.Info("托盘菜单关闭：前台窗口已切换到其他程序。");
            CloseMenu();
            return;
        }

        bool buttonDown =
            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0 ||
            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_RBUTTON) & 0x8000) != 0;
        if (!buttonDown) return;

        // 连菜单窗口句柄都没拿到时，无法可靠区分“点在菜单里”和“点在菜单外”，
        // 这种情况宁可交给 WPF 自身的 StaysOpen 处理，也不要误关菜单。
        if (_menuHwnd == IntPtr.Zero) return;

        if (!IsCursorInsideMenu())
            CloseMenu();
    }

    /// <summary>
    /// 前台窗口是否已经从“打开菜单时的那个窗口”切到了另一个程序的窗口。
    /// 判定细节见 <see cref="TrayForegroundPolicy.HasSwitchedAway"/>（纯函数，已被自测覆盖）。
    /// 这里只负责取真实句柄，以及“没切走就把基线挪过去”，避免同一程序内来回切换被误判。
    /// </summary>
    private bool HasSwitchedToAnotherProgram()
    {
        var foreground = NativeMethods.GetForegroundWindow();
        if (TrayForegroundPolicy.HasSwitchedAway(
                foreground, _foregroundAtOpen, Environment.ProcessId, GetWindowProcessId))
        {
            return true;
        }

        // 没有切走：把基线更新为当前前台，让“任务栏 ↔ 桌面”这类同进程切换不被误判。
        if (foreground != IntPtr.Zero)
            _foregroundAtOpen = foreground;
        return false;
    }

    /// <summary>取窗口所属进程 Id；取不到时返回 0（与任何真实进程都不相等）。</summary>
    private static int GetWindowProcessId(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return 0;
        try
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out var processId);
            return unchecked((int)processId);
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>窗口是否属于本进程；本进程的可见窗口（菜单、子菜单、滑块浮层）都算菜单内部。</summary>
    private static bool IsOwnWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out var processId);
            return processId == (uint)Environment.ProcessId;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>前台窗口是否就是菜单窗口，或菜单弹出的子菜单（owner 链指向菜单 HWND）。</summary>
    private bool IsMenuWindowOrOwnedPopup(IntPtr hwnd)
    {
        if (_menuHwnd == IntPtr.Zero || hwnd == IntPtr.Zero) return false;
        var current = hwnd;
        for (int i = 0; i < 8 && current != IntPtr.Zero; i++)
        {
            if (current == _menuHwnd) return true;
            current = NativeMethods.GetWindow(current, NativeMethods.GW_OWNER);
        }
        return false;
    }

    /// <summary>鼠标是否位于菜单或子菜单窗口内；用于区分“点菜单项”和“点别处”。</summary>
    private bool IsCursorInsideMenu()
    {
        if (!NativeMethods.GetCursorPos(out var point)) return false;

        // 最可靠的一条：鼠标下的窗口属于本进程（菜单、子菜单、滑块浮层、工具提示）。
        var underCursor = NativeMethods.WindowFromPoint(point);
        if (underCursor != IntPtr.Zero && IsOwnWindow(underCursor)) return true;

        if (_menuHwnd == IntPtr.Zero) return false;
        if (PointInWindow(_menuHwnd, point)) return true;

        // 子菜单通常是独立顶层窗口，owner 指向主菜单；递归枚举本线程可见窗口，
        // 只要命中的窗口 owner 链能回到主菜单，就视为菜单内部。
        bool inside = false;
        NativeMethods.EnumThreadWindows(NativeMethods.GetCurrentThreadId(), (hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd)) return true;
            if (PointInWindow(hwnd, point) && IsMenuWindowOrOwnedPopup(hwnd))
            {
                inside = true;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return inside;
    }

    private static bool PointInWindow(IntPtr hwnd, NativeMethods.POINT point)
    {
        if (!NativeMethods.GetWindowRect(hwnd, out var rect)) return false;
        return point.X >= rect.Left && point.X < rect.Right &&
               point.Y >= rect.Top && point.Y < rect.Bottom;
    }

    /// <summary>
    /// v1.9.0：在鼠标位置弹出菜单。
    ///
    /// 两个用途：
    ///  ① 命令行 <c>--menu</c>：极少数机器上托盘图标注册会被系统拒绝
    ///     （Shell_NotifyIcon 返回 ACCESS_DENIED），用户仍能通过它打开设置；
    ///  ② 自动化验证：不必真的去点托盘图标就能把菜单渲染到屏幕上。
    /// </summary>
    public void ShowMenuAtCursor() => ShowMenu();

    /// <summary>供 App 在检测到桌面/其他窗口点击时主动收起托盘菜单。</summary>
    public void CloseMenu()
    {
        StopMenuWatchdog();
        var menu = _menu;
        _menu = null;
        if (menu is null) return;
        try { menu.IsOpen = false; } catch { }
    }

    private ContextMenu BuildMenu(TrayMenuState state)
    {
        var menu = new ContextMenu { StaysOpen = false };
        menu.SetResourceReference(FrameworkElement.StyleProperty, "TrayContextMenuStyle");

        // v1.9.0（需求 1）：标题行直接显示版本号，用户一眼就能确认装的是哪一版。
        // 版本来自程序集（App.BuildTrayState 读取），不在 UI 里写死。
        var title = new MenuItem
        {
            Header = string.IsNullOrWhiteSpace(state.Version)
                ? UiText.Product
                : $"{UiText.Product}  {state.Version}",
            IsEnabled = false,
            FontWeight = FontWeights.SemiBold
        };
        menu.Items.Add(title);
        menu.Items.Add(new Separator());

        var create = new MenuItem { Header = UiText.NewFolder };
        create.Click += (_, _) => InvokeMenuCommand(UiText.NewFolder, () => NewFolderRequested?.Invoke());
        menu.Items.Add(create);

        var names = new MenuItem
        {
            Header = UiText.ShowFolderName,
            IsCheckable = true,
            IsChecked = state.NamesVisible,
            IsEnabled = !state.Locked
        };
        MenuSwitch.SetIsSwitch(names, true);
        names.Click += (_, _) => InvokeMenuCommand(UiText.ShowFolderName, () => ToggleNamesRequested?.Invoke());
        menu.Items.Add(names);

        // 功能 5：大文件夹内部图标名字（与大文件夹名字分开，避免语义混淆）。
        var itemNames = new MenuItem
        {
            Header = UiText.ShowItemNames,
            IsCheckable = true,
            IsChecked = state.ItemNamesVisible,
            IsEnabled = !state.Locked
        };
        MenuSwitch.SetIsSwitch(itemNames, true);
        itemNames.Click += (_, _) => InvokeMenuCommand(UiText.ShowItemNames, () => ToggleItemNamesRequested?.Invoke());
        menu.Items.Add(itemNames);

        // 功能 6：锁定所有大文件夹，禁止移动/缩放/重命名/删除/拖入拖出。
        // v1.13.0：位置移到“隐藏所有大文件夹”下方（两个都是“整体状态”开关，放一起更好找）。

        // v5 调整：文案明确指向“大文件夹命名”，与“显示图标名字”区分开。
        var sizes = new MenuItem { Header = UiText.NameSizeMenu, IsEnabled = !state.Locked };
        MenuValue.SetValue(sizes, $"{state.NameFontSize:0} pt");
        foreach (var size in NameStyle.FontSizeChoices)
        {
            var item = new MenuItem
            {
                Header = $"{size:0} pt",
                IsCheckable = true,
                IsChecked = Math.Abs(state.NameFontSize - size) < 0.1
            };
            var captured = size;
            item.Click += (_, _) => InvokeMenuCommand(
                $"大文件夹名称大小 {captured:0}pt", () => NameFontSizeRequested?.Invoke(captured));
            sizes.Items.Add(item);
        }
        menu.Items.Add(sizes);

        var fonts = new MenuItem { Header = UiText.NameFontMenu, IsEnabled = !state.Locked };
        MenuValue.SetValue(fonts, state.NameFontFamily);
        var choices = _theme.GetFontChoices();
        foreach (var font in choices.Take(14))
        {
            var item = new MenuItem
            {
                Header = font,
                IsCheckable = true,
                IsChecked = string.Equals(font, state.NameFontFamily, StringComparison.OrdinalIgnoreCase)
            };
            var captured = font;
            item.Click += (_, _) => InvokeMenuCommand(
                $"大文件夹名称字体 {captured}", () => NameFontFamilyRequested?.Invoke(captured));
            fonts.Items.Add(item);
        }
        menu.Items.Add(fonts);

        // N3：阴影开关即时生效；关闭时销毁阴影窗口，不保留绘制资源。
        var shadow = new MenuItem
        {
            Header = UiText.FolderShadow,
            IsCheckable = true,
            IsChecked = state.ShowShadow
        };
        MenuSwitch.SetIsSwitch(shadow, true);
        shadow.Click += (_, _) => InvokeMenuCommand(UiText.FolderShadow, () => ToggleShadowRequested?.Invoke());
        menu.Items.Add(shadow);

        // v1.17.0：分割线把“文字相关”与“形状 + 数值”两组分开。
        menu.Items.Add(new Separator());

        // v1.9.0（需求 3）：四种主题。皮肤已移除，只剩这一套“大文件夹”外观。
        // v1.18.0：形式（材质）排在主题（配色）之前——先定“是纯色还是模糊”，再定颜色。
        menu.Items.Add(BuildStyleMenu(state));
        menu.Items.Add(BuildThemeMenu(state));

        // v1.17.0：图标形状与三个滑块归为同一组（需求 6），组前后各一条分割线。
        menu.Items.Add(new Separator());
        menu.Items.Add(BuildIconShapeItem(state));
        menu.Items.Add(BuildNameBackgroundMenu(state));
        menu.Items.Add(BuildCornerRadiusMenu(state));
        menu.Items.Add(BuildBlurMenu(state));
        // v1.18.0：透明度只对纯色形态有意义，非纯色时置灰（仍显示，避免用户找不到）。
        menu.Items.Add(BuildCardOpacityMenu(state));
        menu.Items.Add(new Separator());

        // v1.17.0：关闭所有动效（排在其他整体开关之前）。
        var motion = new MenuItem
        {
            Header = UiText.DisableAnimations,
            IsCheckable = true,
            IsChecked = state.DisableAnimations
        };
        MenuSwitch.SetIsSwitch(motion, true);
        motion.Click += (_, _) => InvokeMenuCommand(UiText.DisableAnimations,
            () => ToggleAnimationsRequested?.Invoke());
        menu.Items.Add(motion);

        // 需求：文案固定为“隐藏所有大文件夹”，开关开 = 已隐藏，关 = 全部显示。
        var hideAll = new MenuItem
        {
            Header = UiText.HideAll,
            IsCheckable = true,
            IsChecked = !state.CardsVisible
        };
        MenuSwitch.SetIsSwitch(hideAll, true);
        hideAll.Click += (_, _) => InvokeMenuCommand(UiText.HideAll, () => ToggleRequested?.Invoke());
        menu.Items.Add(hideAll);

        // v1.13.0：锁定 = “全部图标不可编辑”，与上面的“隐藏”同属整体状态，紧挨着放。
        var locked = new MenuItem
        {
            Header = UiText.LockAll,
            IsCheckable = true,
            IsChecked = state.Locked
        };
        MenuSwitch.SetIsSwitch(locked, true);
        locked.Click += (_, _) => InvokeMenuCommand(UiText.LockAll, () => ToggleLockRequested?.Invoke());
        menu.Items.Add(locked);

        var startup = new MenuItem
        {
            Header = "开机启动",
            IsCheckable = true,
            IsChecked = state.StartWithWindows
        };
        MenuSwitch.SetIsSwitch(startup, true);
        startup.Click += (_, _) => InvokeMenuCommand("开机启动", () => ToggleStartupRequested?.Invoke());
        menu.Items.Add(startup);

        // v1.13.0：启动提示开关。放在“开机启动”下面，两个都是“启动相关”的项，不打断原有顺序。
        var launchToast = new MenuItem
        {
            Header = "启动时显示提示",
            IsCheckable = true,
            IsChecked = state.ShowLaunchToast
        };
        MenuSwitch.SetIsSwitch(launchToast, true);
        launchToast.Click += (_, _) => InvokeMenuCommand("启动时显示提示", () => ToggleLaunchToastRequested?.Invoke());
        menu.Items.Add(launchToast);

        // v5 移除：“刷新引用索引”。该动作已由 ReferenceWatcherService 的文件变更监听
        // 自动执行，手动入口只是重复触发一次同样的扫描。
        // 卡片右键菜单里仍保留“刷新引用”（局部、针对单个大文件夹），不属于此列。

        menu.Items.Add(new Separator());
        var exit = new MenuItem { Header = "退出" };
        exit.Click += (_, _) => InvokeMenuCommand("退出", () => ExitRequested?.Invoke(), closeMenu: true);
        menu.Items.Add(exit);

        // 开关轨道色与单选项选中底色在这里一次性下发（弹出层里 DynamicResource 不可靠）。
        MenuSwitch.ApplyVisuals(menu);
        return menu;
    }

    /// <summary>
    /// v1.9.0（需求 3）：四种主题。
    ///
    /// 「跟随系统」与「自动壁纸取色」都由 ThemeService 在运行时解析成具体的浅/深配方，
    /// 因此这里只需要把用户的选择传出去，菜单本身不做任何颜色计算。
    /// </summary>
    private MenuItem BuildThemeMenu(TrayMenuState state)
    {
        var parent = new MenuItem { Header = UiText.ThemeMenu };
        MenuValue.SetValue(parent, ThemeName(state.Theme));
        AddThemeItem(parent, state, "浅色", CardTheme.Light);
        AddThemeItem(parent, state, "深色", CardTheme.Dark);
        AddThemeItem(parent, state, "跟随系统", CardTheme.System);
        AddThemeItem(parent, state, "自动壁纸取色", CardTheme.Wallpaper);
        return parent;
    }

    /// <summary>主题的中文名（子菜单父项的“当前值”用它显示）。</summary>
    private static string ThemeName(CardTheme theme) => theme switch
    {
        CardTheme.Dark => "深色",
        CardTheme.System => "跟随系统",
        CardTheme.Wallpaper => "自动壁纸取色",
        _ => "浅色"
    };

    /// <summary>
    /// v1.18.0：表面形式三选一（纯色 / 静态模糊 / 实时模糊）。
    ///
    /// 三种形式互斥：静态模糊与实时模糊不会同时生效。实时模糊默认不开——
    /// 它要持续抓屏与模糊，是三者里唯一有明显持续开销的选项。
    /// </summary>
    private MenuItem BuildStyleMenu(TrayMenuState state)
    {
        var parent = new MenuItem { Header = UiText.CardStyleMenu };
        MenuValue.SetValue(parent, StyleName(state.Style));
        AddStyleItem(parent, state, "纯色", CardStyle.Solid);
        AddStyleItem(parent, state, "静态模糊", CardStyle.StaticBlur);
        AddStyleItem(parent, state, "实时模糊（动态壁纸可用）", CardStyle.LiveBlur);
        return parent;
    }

    /// <summary>表面形式的中文名（子菜单父项的“当前值”用它显示）。</summary>
    private static string StyleName(CardStyle style) => style switch
    {
        CardStyle.Solid => "纯色",
        CardStyle.LiveBlur => "实时模糊",
        _ => "静态模糊"
    };

    private void AddStyleItem(MenuItem parent, TrayMenuState state, string text, CardStyle style)
    {
        var item = new MenuItem { Header = text, IsCheckable = true, IsChecked = state.Style == style };
        item.Click += (_, _) => InvokeMenuCommand($"形式 {text}", () => CardStyleRequested?.Invoke(style));
        parent.Items.Add(item);
    }

    /// <summary>
    /// v1.18.0：纯色形态的底色不透明度（0–100%）。
    /// 只作用在底色上——文字、图标、描边始终不透明，拖到 0 也不会看不清内容。
    /// </summary>
    private MenuItem BuildCardOpacityMenu(TrayMenuState state)
    {
        int percent = (int)Math.Round(AppearanceLimits.ClampCardOpacity(state.CardOpacity) * 100);
        var item = BuildSliderMenu(
            UiText.CardOpacity,
            $"{UiText.CardOpacity}：{percent}%",
            0,
            100,
            percent,
            state.Style == CardStyle.Solid
                ? "只影响底色，文字与图标始终不透明"
                : "仅纯色形态生效；当前是模糊形态",
            value => CardOpacityRequested?.Invoke(value / 100.0),
            step: 1,
            format: v => $"{v:0}%");
        // 模糊形态下这条滑块没有作用对象，置灰但仍显示，避免用户以为功能丢了。
        item.IsEnabled = state.Style == CardStyle.Solid;
        return item;
    }

    private void AddThemeItem(MenuItem parent, TrayMenuState state, string text, CardTheme theme)
    {
        var item = new MenuItem { Header = text, IsCheckable = true, IsChecked = state.Theme == theme };
        item.Click += (_, _) => InvokeMenuCommand($"主题 {text}", () => CardThemeRequested?.Invoke(theme));
        parent.Items.Add(item);
    }

    /// <summary>
    /// v1.17.0：图标形状改成**内联一行**（不再是子菜单），并入「形状 + 数值」组。
    ///
    /// 6 个格子：五个遮罩形状 + “无”。“无”不再是一行文字，而是常见的「⊘」图标
    /// （描边圆圈 + 斜杠），和其他形状排在一起，选中的那个有底色 + 强调色。
    /// </summary>
    private MenuItem BuildIconShapeItem(TrayMenuState state)
    {
        // 标签只写形状名，保证一行放得下（完整说明在按钮的 ToolTip 里）。
        var current = state.IconMask == IconMask.None
            ? "无"
            : IconMaskGeometry.DisplayName(state.IconMask);

        var label = new TextBlock { Text = $"{UiText.IconShape}：{current}" };
        label.SetResourceReference(TextBlock.StyleProperty, "MenuLabelStyle");

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
        row.Children.Add(BuildMaskOption(state, IconMask.None));
        foreach (var shape in IconMaskGeometry.Shapes)
            row.Children.Add(BuildMaskOption(state, shape));

        var column = new StackPanel { Width = 272, Margin = new Thickness(2, 2, 2, 2) };
        column.Children.Add(label);
        column.Children.Add(row);

        var item = new MenuItem { Header = column, StaysOpenOnClick = true };
        return item;
    }

    /// <summary>单个形状按钮：34×34 的圆角方块里画一个 24 的遮罩形状。</summary>
    private UIElement BuildMaskOption(TrayMenuState state, IconMask shape)
    {
        bool selected = state.IconMask == shape;
        var host = new Border
        {
            Width = 42,
            Height = 42,
            Margin = new Thickness(1, 0, 1, 0),
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = IconMaskGeometry.DisplayName(shape)
        };
        host.SetResourceReference(Border.BackgroundProperty, selected ? "MenuHoverStrongBrush" : "MenuHoverBrush");

        // “无”不是遮罩形状，没有可填充的几何：画一个常见的水印/禁止符号（圆圈 + 斜杠）。
        var color = selected
            ? ThemeService.MenuAccentBrush()
            : (Application.Current?.TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.Black);
        System.Windows.Shapes.Path path;
        if (shape == IconMask.None)
        {
            path = new System.Windows.Shapes.Path
            {
                Data = BuildNoneGlyph(24),
                Width = 24,
                Height = 24,
                Stretch = Stretch.Fill,
                Stroke = color,
                StrokeThickness = 2,
                Fill = Brushes.Transparent,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        else
        {
            path = new System.Windows.Shapes.Path
            {
                Data = IconMaskGeometry.Build(shape, 24),
                Width = 24,
                Height = 24,
                Stretch = Stretch.Fill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                // 选中的形状用强调色（见 AccentBrush 的“不透明 + 对比度”保护），其余用主文字色。
                Fill = color
            };
        }
        host.Child = path;

        host.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            InvokeMenuCommand($"图标遮罩 {IconMaskGeometry.DisplayName(shape)}",
                () => IconMaskRequested?.Invoke(shape));
        };
        return host;
    }

    /// <summary>「无」的图标：一个描边圆 + 一条 45° 斜杠（常见“禁止/无”符号）。</summary>
    private static Geometry BuildNoneGlyph(double size)
    {
        double r = size / 2 - 1.2;
        double d = r * 0.7071;
        var circle = new EllipseGeometry(new Point(size / 2, size / 2), r, r);
        var slash = new LineGeometry(
            new Point(size / 2 - d, size / 2 + d),
            new Point(size / 2 + d, size / 2 - d));
        var group = new GeometryGroup { Children = { circle, slash } };
        group.Freeze();
        return group;
    }

    /// <summary>
    /// 托盘菜单命令的统一出口。
    ///
    /// 为什么不在 Click 里直接调用：
    ///  - Click 触发时弹出菜单（以及子菜单）尚未销毁，此时立刻重建卡片窗口 / 结束消息循环，
    ///    WPF 可能在菜单收尾过程中丢掉后续操作，表现为「点了菜单项但什么都没发生」；
    ///  - 菜单应在命令执行前先收起，用户看到的是「点一下、菜单消失、效果生效」。
    ///
    /// 因此这里先关菜单，再把命令排到下一轮消息循环（Background 优先级）执行，
    /// 并统一兜住异常、写一条 INFO 日志，便于用户日志里确认命令是否真的到达。
    /// </summary>
    /// <param name="name">命令名，仅用于日志。</param>
    /// <param name="command">要执行的动作。</param>
    /// <param name="closeMenu">是否显式关闭菜单（退出前必须关，避免弹出窗口残留）。</param>
    private void InvokeMenuCommand(string name, Action command, bool closeMenu = true)
    {
        if (closeMenu) CloseMenu();
        _source.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed) return;
            try
            {
                LogService.Info($"托盘命令：{name}");
                command();
            }
            catch (Exception ex)
            {
                LogService.Error($"托盘命令执行失败：{name}", ex);
            }
        }), DispatcherPriority.Background);
    }

    /// <summary>
    /// 功能 7：构建“大文件夹名称背景透明度”连续滑块。
    /// 菜单每次打开都重新生成，值来自 StateProvider；拖动时通过事件即时写配置。
    /// 文案按要求统一为“大文件夹名称背景透明度”，功能与原来完全一致（0–100% 无级调节）。
    /// </summary>
    private MenuItem BuildNameBackgroundMenu(TrayMenuState state)
    {
        var item = new MenuItem
        {
            Header = UiText.NameBackgroundOpacity,
            StaysOpenOnClick = true
        };

        var panel = new StackPanel { Width = 232, Margin = new Thickness(2, 1, 2, 1) };
        var label = new TextBlock
        {
            Text = FormatOpacityLabel(state.NameBackgroundOpacity),
            FontSize = 12,
            Margin = new Thickness(2, 0, 2, 2)
        };
        label.SetResourceReference(TextElement.ForegroundProperty, "TextSecondaryBrush");

        // v1.9.0：换成自绘滑块（参考图样式：圆角轨道 + 强调色已选段 + 白色圆形滑块）。
        // 不用 WPF Slider：菜单弹出层里 DynamicResource 与 ControlTemplate 部件都不稳定，
        // 实测会出现“已选段填充消失”，自绘图元没有这个问题。
        var slider = new MiniSlider(0, 100, Math.Round(Math.Clamp(state.NameBackgroundOpacity, 0, 1) * 100))
        {
            Width = 220,
            Step = 1,
            FillBrush = ThemeService.MenuAccentBrush(),
            TrackBrush = ThemeService.MenuTrackBrush()
        };
        slider.ValueChanged += percent =>
        {
            label.Text = FormatOpacityLabel(percent / 100.0);
            NameBackgroundOpacityRequested?.Invoke(percent / 100.0);
        };

        panel.Children.Add(label);
        panel.Children.Add(slider);
        var hint = new TextBlock
        {
            Text = "0% = 无背景，按 1% 步进",
            FontSize = 10.5,
            Margin = new Thickness(2, 2, 2, 0)
        };
        hint.SetResourceReference(TextElement.ForegroundProperty, "TextSecondaryBrush");
        panel.Children.Add(hint);
        item.Header = panel;
        return item;
    }

    /// <summary>滑块标签文案：大文件夹名称背景透明度：58%；0% 时明确写出“无背景”更直观。</summary>
    private static string FormatOpacityLabel(double opacity)
    {
        var percent = Math.Round(Math.Clamp(opacity, 0, 1) * 100);
        return $"{UiText.NameBackgroundOpacity}：{percent:0}%";
    }

    /// <summary>
    /// v1.8.0：通用的“带滑块的菜单项”。
    /// 菜单每次打开都重新生成，值来自 StateProvider（见 <see cref="BuildMenu"/>）；
    /// 拖动过程中通过回调即时生效，<c>StaysOpenOnClick</c> 保证拖滑块时菜单不关闭。
    /// </summary>
    private static MenuItem BuildSliderMenu(string header, string labelText, double min, double max,
        double value, string hint, Action<double> onChanged, double step = 0,
        Func<double, string>? format = null)
    {
        var item = new MenuItem
        {
            Header = header,
            StaysOpenOnClick = true
        };

        var panel = new StackPanel { Width = 232, Margin = new Thickness(2, 1, 2, 1) };
        var label = new TextBlock
        {
            Text = labelText,
            FontSize = 12,
            Margin = new Thickness(2, 0, 2, 2)
        };
        label.SetResourceReference(TextElement.ForegroundProperty, "TextSecondaryBrush");

        var slider = new MiniSlider(min, max, value)
        {
            Width = 220,
            Step = step,
            FillBrush = ThemeService.MenuAccentBrush(),
            TrackBrush = ThemeService.MenuTrackBrush()
        };
        slider.ValueChanged += v =>
        {
            label.Text = $"{header}：{(format?.Invoke(v) ?? $"{v:0}")} / {max:0}";
            onChanged(v);
        };

        panel.Children.Add(label);
        panel.Children.Add(slider);

        var hintBlock = new TextBlock
        {
            Text = hint,
            FontSize = 10.5,
            Margin = new Thickness(2, 2, 2, 0)
        };
        hintBlock.SetResourceReference(TextElement.ForegroundProperty, "TextSecondaryBrush");
        panel.Children.Add(hintBlock);

        item.Header = panel;
        return item;
    }

    /// <summary>v1.8.0：卡片圆角弧度滑块（0 = 直角，最大值 = 当前皮肤的标准圆角）。</summary>
    private MenuItem BuildCornerRadiusMenu(TrayMenuState state)
    {
        double max = AppearanceLimits.StandardCornerRadius;
        double scale = AppearanceLimits.ClampCornerScale(state.CornerRadiusScale);
        return BuildSliderMenu(
            UiText.CornerRadius,
            $"{UiText.CornerRadius}：{max * scale:0} / {max:0} px",
            0,
            max,
            Math.Round(max * scale),
            "拖到 0 即直角；最大值是标准圆角 60 px（整数）",
            value => CornerRadiusScaleRequested?.Invoke(max <= 0.1 ? 0 : value / max),
            step: 1);
    }

    /// <summary>
    /// v1.17.0：模糊数值（一级菜单项，0–30 整数）。
    /// 同时作用于卡片磨砂与展开背景；0 = 关闭模糊（卡片纯色玻璃、展开背景清晰壁纸）。
    /// </summary>
    private MenuItem BuildBlurMenu(TrayMenuState state)
    {
        bool off = state.PanelBlurRadius <= BackdropService.BlurThreshold;
        string label = $"{UiText.PanelBlurRadius}：" +
                       $"{(off ? "关闭" : $"{state.PanelBlurRadius:0}")} / {AppearanceLimits.MaxPanelBlurRadius:0}";
        return BuildSliderMenu(
            UiText.PanelBlurRadius,
            label,
            0,
            AppearanceLimits.MaxPanelBlurRadius,
            state.PanelBlurRadius,
            "0 = 关闭模糊；同时作用于大文件夹与展开背景，拖动即时生效",
            value => PanelBlurRadiusRequested?.Invoke(value),
            step: 1,
            // 0 不是“最轻的模糊”，而是彻底关闭——标签直接写“关闭”更清楚。
            format: v => v <= 0.5 ? "关闭" : $"{v:0}");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseMenu();
        try
        {
            if (_menuWatchdog is not null)
            {
                _menuWatchdog.Stop();
                _menuWatchdog.Tick -= OnMenuWatchdogTick;
                _menuWatchdog = null;
            }
        }
        catch { }

        if (_added)
        {
            var data = CreateData();
            NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_DELETE, ref data);
            _added = false;
        }

        try
        {
            _source.RemoveHook(WndProc);
            _source.Dispose();
        }
        catch { }

        if (_ownsIcon && _hicon != IntPtr.Zero)
            NativeMethods.DestroyIcon(_hicon);
    }
}
