// 文件：src\DesktopBigFolder\Native\ShellCom.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.Runtime.InteropServices;
using System.Text;

namespace DesktopBigFolder.Native;

/// <summary>
/// Shell 快捷方式与图标 COM 互操作。
/// 这里不使用 dynamic / Type.GetTypeFromProgID / 反射执行外部字符串，
/// 所有接口均为固定 COM 契约，避免 E3 所禁止的“反射执行外部字符串”。
/// </summary>
internal static class ShellCom
{
    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    internal class ShellLinkCoClass
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    internal interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short wHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int iShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int iIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    internal interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string? pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SIZE
    {
        public int cx;
        public int cy;
        public SIZE(int x, int y) { cx = x; cy = y; }
    }

    [Flags]
    internal enum SIIGBF
    {
        RESIZETOFIT = 0x00,
        BIGGERSIZEOK = 0x01,
        MEMORYONLY = 0x02,
        ICONONLY = 0x04,
        THUMBNAILONLY = 0x08,
        INCACHEONLY = 0x10
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    internal interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    internal static extern void SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string path,
        IntPtr pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object shellItem);

    internal static readonly Guid IID_IShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    /// <summary>
    /// 解析 .lnk 的目标、图标位置和工作目录。调用方负责释放 COM 对象。
    /// 失败返回 false，不抛异常，由上层按“失效引用”处理。
    ///
    /// hasIdList：快捷方式是否带 Shell 目标 IDList。Store 应用/特殊 Shell 快捷方式
    /// （例如 spacedesk DRIVER Console）可能没有传统文件目标，GetPath 返回空，
    /// 但仍带 IDList，可由 ShellExecute 正常打开；调用方据此决定是否接受该 .lnk。
    /// </summary>
    public static bool TryReadShortcut(
        string shortcutPath,
        out string? targetPath,
        out string? iconPath,
        out int iconIndex,
        out bool hasIdList)
    {
        targetPath = null;
        iconPath = null;
        iconIndex = 0;
        hasIdList = false;
        object? linkObject = null;
        try
        {
            linkObject = new ShellLinkCoClass();
            var link = (IShellLinkW)linkObject;
            var persist = (IPersistFile)linkObject;
            persist.Load(shortcutPath, 0);

            var pathBuffer = new StringBuilder(1024);
            link.GetPath(pathBuffer, pathBuffer.Capacity, IntPtr.Zero, 0);
            targetPath = pathBuffer.ToString();

            // Shell 的 PIDL 由 COM 任务分配器分配；无论是否为空都必须释放。
            link.GetIDList(out var pidl);
            hasIdList = pidl != IntPtr.Zero;
            if (pidl != IntPtr.Zero)
                Marshal.FreeCoTaskMem(pidl);

            var iconBuffer = new StringBuilder(1024);
            link.GetIconLocation(iconBuffer, iconBuffer.Capacity, out iconIndex);
            iconPath = iconBuffer.ToString();
            return hasIdList || !string.IsNullOrWhiteSpace(targetPath);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (linkObject is not null && Marshal.IsComObject(linkObject))
                Marshal.FinalReleaseComObject(linkObject);
        }
    }
}
