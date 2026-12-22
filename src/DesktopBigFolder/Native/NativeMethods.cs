// 文件：src\DesktopBigFolder\Native\NativeMethods.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.Runtime.InteropServices;
using System.Text;

namespace DesktopBigFolder.Native;

/// <summary>
/// 集中声明 Win32 / Shell / DWM 互操作。所有句柄均由调用方按生命周期释放；
/// 本文件不保存静态可变窗口句柄，避免 Explorer 重启后使用悬空句柄。
/// </summary>
 internal static class NativeMethods
{
    public const int WM_APP = 0x8000;
    public const int WM_TRAYICON = WM_APP + 1;
    public const int WM_LBUTTONUP = 0x0202;
    public const int WM_LBUTTONDBLCLK = 0x0203;
    public const int WM_RBUTTONUP = 0x0205;
    public const int WM_ACTIVATE = 0x0006;
    public const int WM_WINDOWPOSCHANGING = 0x0046;
    public const int WA_INACTIVE = 0;

    public const int SW_HIDE = 0;
    public const int SW_SHOW = 5;
    public const int SW_SHOWNOACTIVATE = 4;

    public static readonly IntPtr HWND_TOP = IntPtr.Zero;
    public static readonly IntPtr HWND_BOTTOM = new(1);
    /// <summary>v1.8.0：展开视图要用它压在任务栏之上。</summary>
    public static readonly IntPtr HWND_TOPMOST = new(-1);

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_NOOWNERZORDER = 0x0200;
    public const uint SWP_SHOWWINDOW = 0x0040;

    /// <summary>
    /// SWP_FRAMECHANGED：让系统重新计算窗口框架（并重发 WM_NCCALCSIZE/WM_PAINT）。
    /// v1.9.0 用它做“一次性重呈现”：分层窗口的首帧像素偶尔没被推送，重发一轮就能补上。
    /// </summary>
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_HIDEWINDOW = 0x0080;

    public const int WS_CHILD = 0x40000000;
    public const int WS_VISIBLE = 0x10000000;
    public const int WS_CLIPSIBLINGS = 0x04000000;
    public const int WS_CLIPCHILDREN = 0x02000000;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    public const int GWL_EXSTYLE = -20;
    public const int WM_NCHITTEST = 0x0084;
    public const int HTTRANSPARENT = -1;

    public const int VK_LBUTTON = 0x01;
    public const int VK_RBUTTON = 0x02;
    public const int SM_CXDOUBLECLK = 36;
    public const int SM_CYDOUBLECLK = 37;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
        public POINT(int x, int y) { X = x; Y = y; }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    /// <summary>
    /// WM_WINDOWPOSCHANGING 的 WINDOWPOS 结构。
    /// 用于把卡片的所有 Z 序变化强制压到 HWND_BOTTOM，避免任何交互把卡片带到前台。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE
    {
        public int cx;
        public int cy;
        public SIZE(int x, int y) { cx = x; cy = y; }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MARGINS
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    /// <summary>显示器工作区信息（物理像素）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    /// <summary>显式尺寸的小型 POINT，供 OLE 拖放接口使用。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct POINTL
    {
        public int x;
        public int y;
    }

    public const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    public const uint NIF_MESSAGE = 0x00000001;
    public const uint NIF_ICON = 0x00000002;
    public const uint NIF_TIP = 0x00000004;
    public const uint NIM_ADD = 0x00000000;
    public const uint NIM_MODIFY = 0x00000001;
    public const uint NIM_DELETE = 0x00000002;
    public const uint NIM_SETVERSION = 0x00000004;
    public const uint NOTIFYICON_VERSION_4 = 4;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? windowName);

    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetParent(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);

    public const uint GW_OWNER = 4;

    /// <summary>
    /// 打印窗口内容到指定 DC。PW_RENDERFULLCONTENT(2) 走 DWM 的重定向表面，
    /// 能取到 DirectX/合成内容；不带这个标志时硬件渲染窗口通常是黑的。
    /// 展开背景的壁纸校准用它取“真实桌面”作为对齐基准。
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    public const uint PW_RENDERFULLCONTENT = 0x00000002;

    /// <summary>
    /// 临时切换当前线程的 DPI 感知上下文，返回原上下文（用完必须还原）。
    ///
    /// v1.19.0：调用方是 PerMonitorV2 进程，而 Progman 是 DPI 不感知的传统窗口；
    /// 在这种组合下 PrintWindow 会返回 FALSE 且画不出内容（实测）。切成 UNAWARE 后
    /// 就能正常渲染出壁纸层，这是壁纸放置校准能拿到“真实桌面”的前提。
    /// </summary>
    [DllImport("user32.dll")]
    public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    public static readonly IntPtr DPI_AWARENESS_CONTEXT_UNAWARE = new(-1);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    public delegate bool EnumThreadWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumThreadWindows(uint threadId, EnumThreadWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "GetWindowLongPtrW")]
    public static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowLongPtrW")]
    public static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    public const int GWLP_HWNDPARENT = -8;

    /// <summary>
    /// 尝试把顶层工具窗口的 owner 设为 Explorer 桌面（Progman），使其随桌面层级，
    /// 但不成为 Explorer 子窗口。失败时保持普通顶层窗口，不影响功能。
    /// </summary>
    public static bool TrySetDesktopOwner(IntPtr hwnd)
    {
        try
        {
            var progman = FindWindow("Progman", null);
            if (progman == IntPtr.Zero) return false;
            var previous = SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, progman);
            var error = Marshal.GetLastWin32Error();
            return error == 0 || previous != IntPtr.Zero;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetParent(IntPtr child, IntPtr newParent);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool ScreenToClient(IntPtr hwnd, ref POINT point);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool ShowWindow(IntPtr hwnd, int cmd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int GetClassName(IntPtr hwnd, StringBuilder buffer, int maxCount);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll")]
    public static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessage(string message);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hwnd);

    /// <summary>
    /// 广播 WM_SETTINGCHANGE，让 Explorer 重新读取 Shell 显示设置（例如“显示桌面图标”）。
    /// 只做通知，不写入任何注册表值；失败不影响调用方。
    /// lParam 用 string 直接封送，避免手工分配 HGlobal 造成泄漏。
    /// </summary>
    public static void BroadcastSettingChange(string area)
    {
        try
        {
            SendMessageTimeoutString(HWND_BROADCAST, WM_SETTINGCHANGE, IntPtr.Zero, area,
                0x0002 /*SMTO_ABORTIFHUNG*/, 1000, out _);
        }
        catch { }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutString(
        IntPtr hwnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromPoint(POINT point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [DllImport("shcore.dll")]
    public static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    public const int MDT_EFFECTIVE_DPI = 0;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SendMessageTimeout(
        IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr LoadIcon(IntPtr instance, IntPtr iconName);

    public static readonly IntPtr IDI_APPLICATION = new(32512);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool AttachConsole(uint processId);

    public const uint ATTACH_PARENT_PROCESS = 0xFFFFFFFF;

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern bool DeleteObject(IntPtr hObject);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr ExtractIconEx(string file, int index, out IntPtr largeIcon, out IntPtr smallIcon, uint count);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SHGetFileInfo(
        string path, uint fileAttributes, ref SHFILEINFO info, uint infoSize, uint flags);

    // 必须显式 Unicode：NOTIFYICONDATA 里的 szTip/szInfo 是 ByValTStr，
    // 用 ANSI 编组会走 Shell_NotifyIconA + 528 字节结构，中文提示语会被转成本地代码页。
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    /// <summary>通知 Shell 关联/菜单发生变化，让桌面右键菜单即时刷新。</summary>
    [DllImport("shell32.dll")]
    public static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    /// <summary>通知 Shell 单个路径属性变化（例如隐藏/恢复桌面文件）。</summary>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern void SHChangeNotify(int eventId, uint flags, string item1, IntPtr item2);

    public const int SHCNE_ASSOCCHANGED = 0x08000000;
    public const int SHCNE_UPDATEITEM = 0x00002000;

    /// <summary>目录内容发生变化（文件被移入/移出），用于让桌面立即增删图标。</summary>
    public const int SHCNE_UPDATEDIR = 0x00001000;
    public const uint SHCNF_IDLIST = 0x0000;
    public const uint SHCNF_PATHW = 0x0005;

    /// <summary>
    /// 通知 Shell 某个目录的内容变了（有文件被移入/移出）。
    /// 只做刷新通知，不改任何文件；失败静默忽略，避免影响收纳流程。
    /// </summary>
    public static void NotifyDirectoryChanged(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return;
        try
        {
            SHChangeNotify(SHCNE_UPDATEDIR, SHCNF_PATHW, directory!, IntPtr.Zero);
        }
        catch { }
    }

    /// <summary>
    /// 追加窗口扩展样式（复用文件顶部已有的 WS_EX_* 常量与 Get/SetWindowLongPtr）。
    /// 用于拖出时的幽灵窗口：鼠标穿透、不抢焦点、不进 Alt+Tab。
    /// 只改本程序自己创建的窗口，不触碰其他进程。
    /// </summary>
    public static void AddExtendedStyle(IntPtr hwnd, int style)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var current = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            // style 为非负的扩展样式位；先转 uint 再扩展，避免符号位带出高位垃圾（CS0675）。
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(current | (uint)style));
        }
        catch { }
    }

    /// <summary>让 SHChangeNotify 同步把通知送达，避免“改了设置但桌面没刷新”。</summary>
    public const uint SHCNF_FLUSH = 0x1000;

    /// <summary>广播设置变化（WM_SETTINGCHANGE）时使用的伪窗口句柄。</summary>
    public static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

    public const int WM_SETTINGCHANGE = 0x001A;

    // ---- OLE 拖放（F3）----
    // 使用原生 IDropTarget 接收 Explorer 的 CF_HDROP，避免 WPF AllowDrop 在
    // 分层/无边框 HwndSource 上偶发收不到拖放消息。该接口只读取路径，不执行文件内容。
    [DllImport("ole32.dll")]
    public static extern int OleInitialize(IntPtr reserved);

    [DllImport("ole32.dll")]
    public static extern void OleUninitialize();

    [DllImport("ole32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    public static extern void RegisterDragDrop(IntPtr hwnd, IDropTarget dropTarget);

    [DllImport("ole32.dll", PreserveSig = false)]
    public static extern void RevokeDragDrop(IntPtr hwnd);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern uint DragQueryFile(IntPtr hDrop, uint fileIndex, StringBuilder? fileName, uint cch);

    [DllImport("shell32.dll")]
    public static extern void DragFinish(IntPtr hDrop);

    [DllImport("ole32.dll")]
    public static extern void ReleaseStgMedium(ref System.Runtime.InteropServices.ComTypes.STGMEDIUM medium);

    public const uint SHGFI_ICON = 0x000000100;
    public const uint SHGFI_LARGEICON = 0x000000000;
    public const uint SHGFI_SMALLICON = 0x000000001;
    public const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    /// <summary>Windows 11 系统背景类型：2=Mica，3=Acrylic，4=Tabbed。</summary>
    public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    // ---- v1.18.0：抓屏显示亲和性 ----
    // 实时动态模糊要让卡片“看见自己背后的桌面”，而抓屏一定会抓到卡片自身
    // （上一帧画出来的模糊底），形成“模糊套模糊”的自反馈：几次之后就收敛成
    // 一块静止的死色，动态壁纸在里面彻底不动。
    // WDA_EXCLUDEFROMCAPTURE 让窗口在抓屏画面里消失，露出的正是背后的内容——
    // 这是唯一不引入画面残影的官方手段（项目实测：开启时两帧像素差 9.25，
    // 关闭时 0.063，即背景被冻结）。
    // 副作用：卡片在用户的截图/录屏/直播里也会不可见，因此只在实时模糊形态下启用。
    public const uint WDA_NONE = 0x00000000;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    /// <summary>
    /// 设置窗口是否从抓屏画面中排除。失败（老系统 / 非顶层窗口）返回 false，
    /// 调用方据此降级：实时模糊仍可运行，只是会带上自反馈的轻微残影。
    /// </summary>
    public static bool TrySetCaptureExcluded(IntPtr hwnd, bool excluded)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;
        try
        {
            return SetWindowDisplayAffinity(hwnd, excluded ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>找到 Explorer 桌面宿主窗口（DefView 的父窗口）。不向 Explorer 注入代码。</summary>
    public static IntPtr FindDesktopHost()
    {
        var progman = FindWindow("Progman", null);
        var defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defView != IntPtr.Zero)
            return GetParent(defView) is { } parent && parent != IntPtr.Zero ? parent : progman;

        // 某些系统上 DefView 挂在同级 WorkerW 下，枚举一次即可。
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            var child = FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (child != IntPtr.Zero)
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found != IntPtr.Zero ? found : progman;
    }

    // ---- 进程完整性（提权检测）----
    // 依据：Windows UIPI 会阻止较低完整性进程（Explorer）向较高完整性窗口（本程序）
    // 投递 OLE 拖放消息。若主程序被以管理员身份启动，从桌面拖入图标会全部失败，
    // 因此启动时检测一次，并通过资源管理器以普通权限重启（见 App）。
    public const uint TOKEN_QUERY = 0x0008;
    public const int TokenElevation = 20;

    [StructLayout(LayoutKind.Sequential)]
    public struct TOKEN_ELEVATION
    {
        public int TokenIsElevated;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool GetTokenInformation(
        IntPtr token, int infoClass, out TOKEN_ELEVATION info, int infoLength, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    public static extern IntPtr GetCurrentProcess();

    /// <summary>当前进程是否处于提权（高完整性）状态；查询失败时按“未提权”处理。</summary>
    public static bool IsProcessElevated()
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out token)) return false;
            if (!GetTokenInformation(token, TokenElevation, out var info,
                    Marshal.SizeOf<TOKEN_ELEVATION>(), out _)) return false;
            return info.TokenIsElevated != 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }

    // ---------------------------------------------------------------------
    // v1.8.0：显示器几何（按显示器取工作区/DPI）、刷新率与屏幕像素捕获。
    // ---------------------------------------------------------------------

    public const uint MONITOR_DEFAULTTOPRIMARY = 1;

    [DllImport("gdi32.dll")]
    public static extern bool DeleteDC(IntPtr dc);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    [DllImport("gdi32.dll")]
    public static extern int GetDeviceCaps(IntPtr dc, int index);

    /// <summary>GetDeviceCaps 索引：垂直刷新率（Hz）。</summary>
    public const int VREFRESH = 116;

    /// <summary>
    /// v1.9.0：DEVMODE（Unicode 版）。
    ///
    /// 只用到 dmPelsWidth/dmPelsHeight/dmBitsPerPel/dmDisplayFrequency 四个字段，
    /// 但结构体必须完整声明——EnumDisplaySettings 会按 dmSize 校验并整体写入，
    /// 少一个字段就会写越界（表现为读到垃圾刷新率或直接崩）。
    /// 字段布局严格对应 Windows 的 DEVMODEW（含 dmOrientation 那组联合体）。
    /// </summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;

        public short dmOrientation;
        public short dmPaperSize;
        public short dmPaperLength;
        public short dmPaperWidth;
        public short dmScale;
        public short dmCopies;
        public short dmDefaultSource;
        public short dmPrintQuality;

        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    /// <summary>EnumDisplaySettings 的 iModeNum 特殊值：当前显示模式。</summary>
    public const int ENUM_CURRENT_SETTINGS = -1;

    /// <summary>
    /// 枚举显示模式（v1.9.0：用来找“这块屏支持的最高刷新率”）。
    /// iModeNum 传具体序号或 <see cref="ENUM_CURRENT_SETTINGS"/>。
    /// </summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DEVMODE devMode);

    /// <summary>GetDeviceCaps 索引：屏幕宽度（物理像素）。</summary>
    public const int HORZRES = 8;

    /// <summary>GetDeviceCaps 索引：屏幕高度（物理像素）。</summary>
    public const int VERTRES = 10;

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);

    [DllImport("gdi32.dll")]
    public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

    [DllImport("gdi32.dll")]
    public static extern bool BitBlt(IntPtr dst, int x, int y, int width, int height,
        IntPtr src, int srcX, int srcY, uint rop);

    [DllImport("gdi32.dll")]
    public static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines,
        byte[] bits, ref BITMAPINFO info, uint usage);

    public const uint SRCCOPY = 0x00CC0020;
    public const uint CAPTUREBLT = 0x40000000;
    public const uint DIB_RGB_COLORS = 0;

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        /// <summary>调色板占位；32 位输出不会用到，但结构体必须留出空间。</summary>
        public uint bmiColors;
    }

    /// <summary>任务栏窗口类名（主任务栏）。</summary>
    public const string TaskbarClassName = "Shell_TrayWnd";
}
