// 文件：src\DesktopBigFolder\Native\CardDropTarget.cs
// 说明：F3 的原生 OLE 拖放目标。Explorer 从桌面拖出 .lnk/文件/文件夹时，
// 会通过 CF_HDROP 把路径交给这里；部分 Shell 拖拽源（开始菜单、搜索结果、
// 某些第三方 Shell 扩展、带 AppUserModelID 的快捷方式）只提供
// “Shell IDList Array”，因此这里同时支持 CF_HDROP 与 CFSTR_SHELLIDLIST 两种格式。
// 本类只读取路径字符串，绝不执行文件内容。
// 安全：路径随后交给 ReferenceService 做绝对路径、存在性、UNC/URL 拒绝等校验。

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using DesktopBigFolder.Services;

namespace DesktopBigFolder.Native;

/// <summary>
/// 原生 IDropTarget 接口。与 WPF 的 AllowDrop 相比，直接注册在 HwndSource 上，
/// 不受分层窗口/无边框窗口的 WPF 路由细节影响。
/// </summary>
[ComImport]
[Guid("00000122-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDropTarget
{
    [PreserveSig]
    int DragEnter(
        [MarshalAs(UnmanagedType.Interface)] IDataObject dataObject,
        uint keyState,
        NativeMethods.POINTL point,
        ref uint effect);

    [PreserveSig]
    int DragOver(uint keyState, NativeMethods.POINTL point, ref uint effect);

    [PreserveSig]
    int DragLeave();

    [PreserveSig]
    int Drop(
        [MarshalAs(UnmanagedType.Interface)] IDataObject dataObject,
        uint keyState,
        NativeMethods.POINTL point,
        ref uint effect);
}

/// <summary>
/// 一个卡片窗口的拖放目标。生命周期与 BigFolderWindow 相同：
/// 构造时 RegisterDragDrop，Dispose 时 RevokeDragDrop，避免窗口销毁后 COM 仍回调。
/// </summary>
internal sealed class CardDropTarget : IDropTarget, IDisposable
{
    private const short CF_HDROP = 15;
    private const uint DROPEFFECT_COPY = 1;
    private const uint DROPEFFECT_NONE = 0;

    private readonly IntPtr _hwnd;
    private readonly Action<bool> _setHighlight;
    private readonly Action<string[]> _filesDropped;
    private readonly Func<bool>? _canDrop;
    private bool _registered;
    private bool _disposed;

    // “Shell IDList Array”是注册的剪贴板格式，运行期取 id。
    private static readonly short ShellIdListFormat = (short)RegisterClipboardFormat("Shell IDList Array");

    public CardDropTarget(IntPtr hwnd, Action<bool> setHighlight, Action<string[]> filesDropped,
        Func<bool>? canDrop = null)
    {
        _hwnd = hwnd;
        _setHighlight = setHighlight;
        _filesDropped = filesDropped;
        _canDrop = canDrop;
    }

    /// <summary>
    /// 注册拖放目标。若 WPF 已经在该 HWND 上注册过，先 Revoke 再注册，
    /// 确保只有一个 IDropTarget，避免 Explorer 拖放消息被旧目标吞掉。
    /// </summary>
    public bool Register()
    {
        if (_disposed || _registered || _hwnd == IntPtr.Zero) return false;
        try
        {
            try { NativeMethods.RevokeDragDrop(_hwnd); } catch { /* 未注册时忽略 */ }
            NativeMethods.RegisterDragDrop(_hwnd, this);
            _registered = true;
            LogService.Info($"原生拖放目标已注册：hwnd=0x{_hwnd:X}");
            return true;
        }
        catch (Exception ex)
        {
            LogService.Warn($"原生拖放目标注册失败，回退 WPF AllowDrop：{ex.GetType().Name}");
            return false;
        }
    }

    public int DragEnter(IDataObject dataObject, uint keyState, NativeMethods.POINTL point, ref uint effect)
    {
        if (_disposed || (_canDrop is not null && !_canDrop()))
        {
            effect = DROPEFFECT_NONE;
            return 0;
        }

        // 只有能真正解析出本机路径的拖拽才高亮，避免“显示可放置但松手无反应”。
        if (!CanReadPaths(dataObject))
        {
            effect = DROPEFFECT_NONE;
            return 0;
        }

        effect = DROPEFFECT_COPY;
        _setHighlight(true);
        return 0;
    }

    public int DragOver(uint keyState, NativeMethods.POINTL point, ref uint effect)
    {
        effect = _disposed || (_canDrop is not null && !_canDrop()) ? DROPEFFECT_NONE : DROPEFFECT_COPY;
        return 0;
    }

    public int DragLeave()
    {
        _setHighlight(false);
        return 0;
    }

    public int Drop(IDataObject dataObject, uint keyState, NativeMethods.POINTL point, ref uint effect)
    {
        effect = DROPEFFECT_NONE;
        _setHighlight(false);
        if (_disposed || (_canDrop is not null && !_canDrop())) return 0;

        var files = ReadPaths(dataObject);
        if (files.Length > 0)
        {
            // 记录实际收到的路径，便于排查“某些图标拖不进来”。
            LogService.Info($"拖放收到 {files.Length} 个路径：{string.Join(" | ", files.Take(6))}" +
                            (files.Length > 6 ? " …" : string.Empty));
            _filesDropped(files);
            effect = DROPEFFECT_COPY;
        }
        else
        {
            // 不得静默失败：把拖拽源提供的格式写进日志，便于定位是哪种拖拽源。
            LogService.Warn($"拖放未取到可用路径；拖拽源提供的格式：{DescribeFormats(dataObject)}");
        }
        return 0;
    }

    /// <summary>是否至少能用一种受支持的格式读出路径。</summary>
    private static bool CanReadPaths(IDataObject dataObject)
        => HasFormat(dataObject, CF_HDROP, TYMED.TYMED_HGLOBAL) ||
           HasFormat(dataObject, ShellIdListFormat, TYMED.TYMED_HGLOBAL);

    private static bool HasFormat(IDataObject dataObject, short format, TYMED tymed)
    {
        if (format == 0) return false;
        try
        {
            var formatEtc = new FORMATETC
            {
                cfFormat = format,
                ptd = IntPtr.Zero,
                dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = -1,
                tymed = tymed
            };
            return dataObject.QueryGetData(ref formatEtc) == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 依次尝试 CF_HDROP 与 Shell IDList Array；两者都失败返回空数组。
    /// </summary>
    private static string[] ReadPaths(IDataObject dataObject)
    {
        if (HasFormat(dataObject, CF_HDROP, TYMED.TYMED_HGLOBAL))
        {
            var files = ReadFileDrop(dataObject);
            if (files.Length > 0) return files;
        }
        if (HasFormat(dataObject, ShellIdListFormat, TYMED.TYMED_HGLOBAL))
        {
            var files = ReadShellIdList(dataObject);
            if (files.Length > 0) return files;
        }
        return Array.Empty<string>();
    }

    private static FORMATETC CreateFormat(short format)
        => new()
        {
            cfFormat = format,
            ptd = IntPtr.Zero,
            dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = -1,
            tymed = TYMED.TYMED_HGLOBAL
        };

    /// <summary>从 CF_HDROP 读出全部路径；由 DragFinish 释放句柄，避免泄漏。</summary>
    private static string[] ReadFileDrop(IDataObject dataObject)
    {
        STGMEDIUM medium = default;
        var format = CreateFormat(CF_HDROP);
        try
        {
            dataObject.GetData(ref format, out medium);
            var hDrop = medium.unionmember;
            if (hDrop == IntPtr.Zero) return Array.Empty<string>();

            uint count = NativeMethods.DragQueryFile(hDrop, uint.MaxValue, null, 0);
            var files = new List<string>((int)Math.Min(count, 128));
            for (uint i = 0; i < count; i++)
            {
                uint length = NativeMethods.DragQueryFile(hDrop, i, null, 0);
                if (length == 0) continue;
                var buffer = new StringBuilder((int)length + 1);
                if (NativeMethods.DragQueryFile(hDrop, i, buffer, (uint)buffer.Capacity) > 0)
                    files.Add(buffer.ToString());
            }
            NativeMethods.DragFinish(hDrop);
            return files.ToArray();
        }
        catch (Exception ex)
        {
            LogService.Warn($"读取 CF_HDROP 失败：{ex.GetType().Name}");
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// 读取 “Shell IDList Array”（CIDA 结构）并解析成本机路径。
    /// CIDA: UINT cidl; UINT aoffset[cidl+1]（偏移相对 CIDA 起始地址，第 0 项是父目录 PIDL）。
    /// 只用 Shell 公开接口（ILCombine + SHGetPathFromIDList）拼接完整 PIDL，
    /// 不解析、不执行任何文件内容。
    /// </summary>
    private static string[] ReadShellIdList(IDataObject dataObject)
    {
        STGMEDIUM medium = default;
        var format = CreateFormat(ShellIdListFormat);
        var files = new List<string>();
        IntPtr block = IntPtr.Zero;
        try
        {
            dataObject.GetData(ref format, out medium);
            block = GlobalLock(medium.unionmember);
            if (block == IntPtr.Zero) return Array.Empty<string>();

            int childCount = Marshal.ReadInt32(block, 0);
            if (childCount <= 0 || childCount > 1024) return Array.Empty<string>();

            // 第 0 个偏移是父目录 PIDL，第 1..cidl 是各子项 PIDL。
            int parentOffset = Marshal.ReadInt32(block, 4);
            var parentPidl = IntPtr.Add(block, parentOffset);

            for (int i = 0; i < childCount; i++)
            {
                int childOffset = Marshal.ReadInt32(block, 4 + (i + 1) * 4);
                var childPidl = IntPtr.Add(block, childOffset);
                var fullPidl = ILCombine(parentPidl, childPidl);
                if (fullPidl == IntPtr.Zero) continue;
                try
                {
                    var buffer = new StringBuilder(1024);
                    if (SHGetPathFromIDList(fullPidl, buffer))
                    {
                        var path = buffer.ToString();
                        if (!string.IsNullOrWhiteSpace(path)) files.Add(path);
                    }
                }
                finally
                {
                    ILFree(fullPidl);
                }
            }
            return files.ToArray();
        }
        catch (Exception ex)
        {
            LogService.Warn($"读取 Shell IDList 失败：{ex.GetType().Name}");
            return Array.Empty<string>();
        }
        finally
        {
            if (block != IntPtr.Zero) GlobalUnlock(medium.unionmember);
            if (medium.unionmember != IntPtr.Zero)
            {
                try { NativeMethods.ReleaseStgMedium(ref medium); } catch { }
            }
        }
    }

    /// <summary>把拖拽源提供的剪贴板格式列出来，仅用于日志诊断。</summary>
    private static string DescribeFormats(IDataObject dataObject)
    {
        var names = new List<string>();
        IEnumFORMATETC? enumerator = null;
        try
        {
            enumerator = dataObject.EnumFormatEtc(DATADIR.DATADIR_GET);
            if (enumerator is null) return "<无法枚举>";
            var buffer = new FORMATETC[1];
            var fetched = new int[1];
            while (enumerator.Next(1, buffer, fetched) == 0 && fetched[0] == 1)
            {
                short id = buffer[0].cfFormat;
                var name = new StringBuilder(128);
                int length = GetClipboardFormatName(id, name, name.Capacity);
                names.Add(length > 0 ? $"{name}({id})" : id.ToString());
                if (names.Count >= 8) break;
            }
            return names.Count == 0 ? "<空>" : string.Join(",", names);
        }
        catch (Exception ex)
        {
            return $"<枚举失败:{ex.GetType().Name}>";
        }
        finally
        {
            if (enumerator is not null && Marshal.IsComObject(enumerator))
                Marshal.ReleaseComObject(enumerator);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormat(string format);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClipboardFormatName(short format, StringBuilder name, int cch);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr handle);

    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern IntPtr ILCombine(IntPtr parent, IntPtr child);

    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern void ILFree(IntPtr pidl);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHGetPathFromIDList(IntPtr pidl, StringBuilder path);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_registered)
        {
            try { NativeMethods.RevokeDragDrop(_hwnd); } catch { }
            _registered = false;
        }
        GC.SuppressFinalize(this);
    }
}
