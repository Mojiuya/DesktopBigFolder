// 文件：src\DesktopBigFolder\Services\MemoryService.cs
// 说明：进程内存整理（v1.12.1）。只作用于本进程，不读取、不修改任何其它程序的内存。

using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;

namespace DesktopBigFolder.Services;

/// <summary>
/// 内存整理：托管堆压缩 + 交还工作集。
///
/// 为什么需要它：这是一个常驻托盘的 WPF 程序，启动时解析 Shell 图标、编译 JIT 代码、
/// 创建 D3D 合成表面，随后长时间处于空闲。.NET 的 GC 只在“有压力”时才回收，
/// Windows 也不会主动把已经用不到的页面从工作集里拿走，于是任务管理器里会一直显示
/// 一个偏高的数字（其中大部分是已经不会再被访问的页面）。
///
/// 做法分两步，都只影响本进程：
///  1. 一次性压缩托管堆（含大对象堆），把展开视图/壁纸/图标换页留下的垃圾立刻归还；
///  2. <c>SetProcessWorkingSetSize(-1, -1)</c> 请系统把当前用不到的工作集页面移出
///     （页面仍在分页文件里，下次访问会按需换入，语义与普通内存压力下的换页完全一致）。
///
/// 只在“确实空闲”的时机调用（启动完成后、展开面板收起后），不在用户操作期间调用，
/// 避免把正在渲染的位图换出导致掉帧。
/// </summary>
internal static class MemoryService
{
    /// <summary>防止重入：整理期间又收到一次请求时直接忽略。</summary>
    private static bool _busy;

    /// <summary>
    /// 执行一次内存整理。
    /// </summary>
    /// <param name="collect">
    /// true = 先做一次阻塞式 GC（只在空闲时机用）；false = 只交还工作集。
    /// </param>
    public static void Trim(bool collect)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            long before = WorkingSetMb();
            long heapBefore = GC.GetTotalMemory(false) / 1048576;

            if (collect)
            {
                // 大对象堆（整屏位图、图标缓冲）默认不压缩，碎片会长期占着地址空间与提交内存。
                // 必须用 Forced：Optimized 允许 GC 在“看起来没压力”时直接跳过，
                // 那样这次整理就只是把页面换出去，托管堆里的面板/位图垃圾仍然留着。
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                // 终结器可能又释放出一批对象，再收一次才是稳定值。
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            }

            using var process = Process.GetCurrentProcess();
            // -1 / -1：交给系统按“当前实际需要”裁剪工作集；等价于 EmptyWorkingSet。
            SetProcessWorkingSetSize(process.Handle, new IntPtr(-1), new IntPtr(-1));

            if (collect)
            {
                LogService.Info($"内存整理：托管堆 {heapBefore} MB → {GC.GetTotalMemory(false) / 1048576} MB，" +
                                $"工作集 {before} MB → {WorkingSetMb()} MB。");
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"内存整理失败：{ex.GetType().Name}");
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>当前工作集（MB），仅用于日志对比。</summary>
    private static long WorkingSetMb()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            process.Refresh();
            return process.WorkingSet64 / 1048576;
        }
        catch
        {
            return -1;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimum, IntPtr maximum);
}
