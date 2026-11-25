// 文件：src\DesktopBigFolder\Native\ShellContextMenu.cs
// 说明：功能 3 的 Windows 原生右键菜单宿主。
// 通过 Shell 的 IContextMenu 接口显示资源管理器同款“打开/打开方式/发送到/属性/第三方扩展”
// 菜单，不拼接命令行、不执行用户输入字符串；菜单命令由 Shell 自己实现。
//
// 本轮增量：把本程序自己的菜单项（打开 / 在资源管理器中显示 / 从大文件夹移除）
// 直接插入同一个原生 HMENU，实现“图标右键菜单里既有原选项又有 Windows 原菜单项”。
// 自定义项的 id 从 0x9000 起，高于 Shell 的 idCmdFirst..idCmdLast（1..0x7FFF），不会冲突。

using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using DesktopBigFolder.Services;

namespace DesktopBigFolder.Native;

/// <summary>插入到原生菜单中的一条自定义命令。</summary>
internal readonly record struct ShellMenuCommand(int Id, string Text);

/// <summary>
/// 包装 Shell 的 IContextMenu/IContextMenu2。生命周期只在一次 Show 调用内，
/// 菜单关闭后立即释放 PIDL、COM 对象和 HMENU，避免资源泄漏。
/// 必须在 STA/UI 线程调用；App 已在 UI 线程 OleInitialize。
/// </summary>
internal static class ShellContextMenu
{
    private const uint CMF_NORMAL = 0x00000000;
    private const uint CMF_EXPLORE = 0x00000004;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_LEFTALIGN = 0x0000;
    private const uint TPM_TOPALIGN = 0x0000;
    private const int WM_DRAWITEM = 0x002B;
    private const int WM_MEASUREITEM = 0x002C;
    private const int WM_INITMENUPOPUP = 0x0117;
    private const int SW_SHOWNORMAL = 1;

    // 自定义菜单项的插入位置控制：MF_BYPOSITION 表示按位置插入。
    private const uint MF_BYPOSITION = 0x00000400;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint MF_STRING = 0x00000000;

    /// <summary>Show 的返回值：用户按 Esc/点击外部取消，未执行任何命令。</summary>
    public const int ResultCancelled = 0;

    /// <summary>Show 的返回值：已把选择交给 Shell（原生命令已执行）。</summary>
    public const int ResultNativeInvoked = -1;

    /// <summary>Show 的返回值：原生菜单未能建立（路径非法/COM 失败），调用方应回退 WPF 菜单。</summary>
    public const int ResultFailed = -2;

    private static readonly Guid IID_IShellFolder =
        new("000214E6-0000-0000-C000-000000000046");
    private static readonly Guid IID_IContextMenu =
        new("000214E4-0000-0000-C000-000000000046");

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214E6-0000-0000-C000-000000000046")]
    private interface IShellFolder
    {
        [PreserveSig]
        int ParseDisplayName(IntPtr hwnd, IntPtr pbc,
            [MarshalAs(UnmanagedType.LPWStr)] string pszDisplayName,
            out uint pchEaten, out IntPtr ppidl, ref uint pdwAttributes);

        [PreserveSig]
        int EnumObjects(IntPtr hwnd, uint grfFlags, out IntPtr ppenumIDList);

        [PreserveSig]
        int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);

        [PreserveSig]
        int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);

        [PreserveSig]
        int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);

        [PreserveSig]
        int CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);

        [PreserveSig]
        int GetAttributesOf(uint cidl, IntPtr apidl, ref uint rgfInOut);

        [PreserveSig]
        int GetUIObjectOf(IntPtr hwndOwner, uint cidl,
            [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] IntPtr[] apidl,
            ref Guid riid, IntPtr rgfReserved, out IntPtr ppv);

        [PreserveSig]
        int GetDisplayNameOf(IntPtr pidl, uint uFlags, IntPtr pName);

        [PreserveSig]
        int SetNameOf(IntPtr hwnd, IntPtr pidl,
            [MarshalAs(UnmanagedType.LPWStr)] string pszName, uint uFlags, out IntPtr ppidlOut);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214E4-0000-0000-C000-000000000046")]
    private interface IContextMenu
    {
        [PreserveSig]
        int QueryContextMenu(IntPtr hMenu, uint indexMenu, int idCmdFirst, int idCmdLast, uint uFlags);

        [PreserveSig]
        int InvokeCommand(ref CMINVOKECOMMANDINFO pici);

        [PreserveSig]
        int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
    }

    /// <summary>IContextMenu2 在 IContextMenu 三个方法后增加 HandleMenuMsg，用于自绘/初始化子菜单。</summary>
    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F4-0000-0000-C000-000000000046")]
    private interface IContextMenu2
    {
        [PreserveSig]
        int QueryContextMenu(IntPtr hMenu, uint indexMenu, int idCmdFirst, int idCmdLast, uint uFlags);

        [PreserveSig]
        int InvokeCommand(ref CMINVOKECOMMANDINFO pici);

        [PreserveSig]
        int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);

        [PreserveSig]
        int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CMINVOKECOMMANDINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        public IntPtr lpParameters;
        public IntPtr lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public IntPtr hIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHParseDisplayName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszName,
        IntPtr pbc,
        out IntPtr ppidl,
        uint sfgaoIn,
        out uint psfgaoOut);

    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHBindToParent(
        IntPtr pidl,
        ref Guid riid,
        out IntPtr ppv,
        out IntPtr ppidlLast);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool InsertMenuW(IntPtr hMenu, uint position, uint flags,
        UIntPtr newItemId, string? newItem);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint flags, UIntPtr newItemId, string? newItem);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int TrackPopupMenuEx(
        IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    /// <summary>
    /// 在指定屏幕坐标显示某路径的 Windows 原生右键菜单。
    /// topCommands 会以分隔线为界插到菜单顶部，bottomCommands 追加到菜单末尾；
    /// 返回值：0=取消；-1=已执行原生命令；&gt;0=用户选中了某个自定义命令的 Id。
    /// 路径非法/COM 失败时返回 0，并记录日志，调用方应回退到纯 WPF 菜单。
    /// </summary>
    public static int Show(string path, int screenX, int screenY,
        IReadOnlyList<ShellMenuCommand>? topCommands = null,
        IReadOnlyList<ShellMenuCommand>? bottomCommands = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return ResultFailed;
        if (!File.Exists(path) && !Directory.Exists(path)) return ResultFailed;

        IntPtr pidl = IntPtr.Zero;
        IntPtr parentPtr = IntPtr.Zero;
        IntPtr contextPtr = IntPtr.Zero;
        IntPtr hMenu = IntPtr.Zero;
        object? contextObject = null;
        object? parentObject = null;
        HwndSource? ownerSource = null;
        HwndSourceHook? hook = null;

        try
        {
            int hr = SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out _);
            if (hr < 0 || pidl == IntPtr.Zero) return ResultFailed;

            // 静态只读 Guid 不能直接做 ref 实参，先复制到局部变量。
            var iidShellFolder = IID_IShellFolder;
            hr = SHBindToParent(pidl, ref iidShellFolder, out parentPtr, out var childPidl);
            if (hr < 0 || parentPtr == IntPtr.Zero || childPidl == IntPtr.Zero) return ResultFailed;

            parentObject = Marshal.GetObjectForIUnknown(parentPtr);
            if (parentObject is not IShellFolder parentFolder) return ResultFailed;

            // 隐藏的 owner 窗口只用于接收菜单消息和作为 TrackPopupMenuEx 的 owner，
            // 不显示、不抢焦点；OLE 已在 App 启动时初始化。
            var parameters = new HwndSourceParameters("DesktopBigFolder.ShellMenu")
            {
                WindowStyle = 0,
                ExtendedWindowStyle = NativeMethods.WS_EX_TOOLWINDOW,
                PositionX = -32000,
                PositionY = -32000,
                Width = 1,
                Height = 1
            };
            ownerSource = new HwndSource(parameters);

            var iidContextMenu = IID_IContextMenu;
            hr = parentFolder.GetUIObjectOf(
                IntPtr.Zero, 1, new[] { childPidl }, ref iidContextMenu, IntPtr.Zero, out contextPtr);
            if (hr < 0 || contextPtr == IntPtr.Zero) return ResultFailed;

            contextObject = Marshal.GetObjectForIUnknown(contextPtr);
            if (contextObject is not IContextMenu contextMenu) return ResultFailed;

            hMenu = CreatePopupMenu();
            if (hMenu == IntPtr.Zero) return ResultFailed;

            hr = contextMenu.QueryContextMenu(hMenu, 0, 1, 0x7FFF, CMF_NORMAL | CMF_EXPLORE);
            if (hr < 0) return ResultFailed;

            // 功能 3：把本程序命令插入同一个 HMENU，用户不必再进二级“更多”子菜单。
            InsertCustomCommands(hMenu, topCommands, bottomCommands, top: true);
            InsertCustomCommands(hMenu, topCommands, bottomCommands, top: false);

            // 让 IContextMenu2 处理 WM_INITMENUPOPUP/WM_DRAWITEM/WM_MEASUREITEM，
            // 否则“发送到”、第三方压缩软件等自绘菜单会空白或缺少子项。
            if (contextObject is IContextMenu2 contextMenu2)
            {
                hook = (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    if (msg is WM_DRAWITEM or WM_MEASUREITEM or WM_INITMENUPOPUP)
                    {
                        contextMenu2.HandleMenuMsg((uint)msg, wParam, lParam);
                        handled = true;
                    }
                    return IntPtr.Zero;
                };
                ownerSource.AddHook(hook);
            }

            // 用 RETURNCMD 直接拿到命令 id；菜单关闭/取消返回 0。
            int command = TrackPopupMenuEx(
                hMenu,
                TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_LEFTALIGN | TPM_TOPALIGN,
                screenX,
                screenY,
                ownerSource.Handle,
                IntPtr.Zero);

            if (command <= 0) return ResultCancelled;

            // 自定义 id 段命中时不调用 Shell，交给调用方处理。
            if (IsCustomCommand(command, topCommands) || IsCustomCommand(command, bottomCommands))
                return command;

            var invoke = new CMINVOKECOMMANDINFO
            {
                cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFO>(),
                fMask = 0,
                hwnd = ownerSource.Handle,
                // idCmdFirst 为 1，Shell 约定把命令偏移放入 lpVerb 低字。
                lpVerb = (IntPtr)(command - 1),
                lpParameters = IntPtr.Zero,
                lpDirectory = IntPtr.Zero,
                nShow = SW_SHOWNORMAL,
                dwHotKey = 0,
                hIcon = IntPtr.Zero
            };
            contextMenu.InvokeCommand(ref invoke);
            return ResultNativeInvoked;
        }
        catch (Exception ex)
        {
            LogService.Warn($"显示 Windows 原生右键菜单失败：{ex.GetType().Name}");
            return ResultFailed;
        }
        finally
        {
            try
            {
                if (ownerSource is not null && hook is not null)
                    ownerSource.RemoveHook(hook);
                ownerSource?.Dispose();
            }
            catch { }
            if (hMenu != IntPtr.Zero) DestroyMenu(hMenu);
            if (contextObject is not null && Marshal.IsComObject(contextObject))
                Marshal.FinalReleaseComObject(contextObject);
            if (contextPtr != IntPtr.Zero) Marshal.Release(contextPtr);
            if (parentObject is not null && Marshal.IsComObject(parentObject))
                Marshal.FinalReleaseComObject(parentObject);
            if (parentPtr != IntPtr.Zero) Marshal.Release(parentPtr);
            if (pidl != IntPtr.Zero) ILFree(pidl);
        }
    }

    /// <summary>
    /// 把自定义命令插入菜单：top=true 时从菜单顶部依次插入（含分隔线），
    /// top=false 时追加到菜单末尾（先分隔线后命令）。
    /// </summary>
    private static void InsertCustomCommands(IntPtr hMenu,
        IReadOnlyList<ShellMenuCommand>? topCommands,
        IReadOnlyList<ShellMenuCommand>? bottomCommands,
        bool top)
    {
        if (hMenu == IntPtr.Zero) return;

        if (top)
        {
            if (topCommands is null || topCommands.Count == 0) return;
            // 逆序插入到位置 0，最终顺序与集合顺序一致。
            for (int i = topCommands.Count - 1; i >= 0; i--)
            {
                var item = topCommands[i];
                InsertMenuW(hMenu, 0, MF_BYPOSITION | MF_STRING,
                    (UIntPtr)(uint)item.Id, item.Text);
            }
            InsertMenuW(hMenu, (uint)topCommands.Count, MF_BYPOSITION | MF_SEPARATOR, UIntPtr.Zero, null);
            return;
        }

        if (bottomCommands is null || bottomCommands.Count == 0) return;
        AppendMenuW(hMenu, MF_SEPARATOR, UIntPtr.Zero, null);
        foreach (var item in bottomCommands)
            AppendMenuW(hMenu, MF_STRING, (UIntPtr)(uint)item.Id, item.Text);
    }

    private static bool IsCustomCommand(int command, IReadOnlyList<ShellMenuCommand>? commands)
    {
        if (commands is null) return false;
        foreach (var item in commands)
        {
            if (item.Id == command) return true;
        }
        return false;
    }
}
