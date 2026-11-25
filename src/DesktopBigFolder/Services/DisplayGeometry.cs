// 文件：src\DesktopBigFolder\Services\DisplayGeometry.cs
// 说明：v1.8.0 按显示器取几何信息（整屏矩形、工作区、DPI 缩放、刷新率）。
//       v1.7.0 及更早一律用 SystemParameters.WorkArea（主显示器、系统 DPI），
//       在副屏或不同缩放比例下会让展开视图的几何与内容错位。

using System.Runtime.InteropServices;
using System.Windows;
using DesktopBigFolder.Native;

namespace DesktopBigFolder.Services;

/// <summary>
/// 一块显示器在 DIP 坐标系下的几何信息。
/// </summary>
/// <param name="BoundsDip">整块屏幕（含任务栏区域）的 DIP 矩形。</param>
/// <param name="WorkAreaDip">工作区（不含任务栏、不含被停靠工具栏占用的边）的 DIP 矩形。</param>
/// <param name="DpiScale">该显示器的有效缩放（100% = 1，125% = 1.25）。</param>
/// <param name="RefreshHz">该显示器当前刷新率（Hz）；探测失败时为 60。</param>
internal sealed record DisplayGeometry(Rect BoundsDip, Rect WorkAreaDip, double DpiScale, int RefreshHz)
{
    /// <summary>工作区相对整屏的内缩：展开视图铺满整屏，但内容仍限制在工作区内。</summary>
    public Thickness WorkAreaMargin => new(
        Math.Max(0, WorkAreaDip.Left - BoundsDip.Left),
        Math.Max(0, WorkAreaDip.Top - BoundsDip.Top),
        Math.Max(0, BoundsDip.Right - WorkAreaDip.Right),
        Math.Max(0, BoundsDip.Bottom - WorkAreaDip.Bottom));

    /// <summary>系统 DPI 下的兜底几何（显示器 API 都失败时用）。</summary>
    public static DisplayGeometry Primary
    {
        get
        {
            var area = SystemParameters.WorkArea;
            var bounds = new Rect(0, 0,
                Math.Max(area.Right, SystemParameters.PrimaryScreenWidth),
                Math.Max(area.Bottom, SystemParameters.PrimaryScreenHeight));
            return new DisplayGeometry(bounds, area, 1, DetectRefreshRate());
        }
    }

    /// <summary>按窗口句柄取它所在显示器的几何；句柄无效时退回主显示器。</summary>
    public static DisplayGeometry ForWindow(IntPtr hwnd)
    {
        try
        {
            var monitor = hwnd != IntPtr.Zero
                ? NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST)
                : NativeMethods.MonitorFromPoint(new NativeMethods.POINT(0, 0), NativeMethods.MONITOR_DEFAULTTOPRIMARY);
            return ForMonitor(monitor);
        }
        catch (Exception ex)
        {
            LogService.Warn($"读取显示器几何失败，退回系统工作区：{ex.GetType().Name}");
            return Primary;
        }
    }

    /// <summary>按 DIP 矩形（例如卡片矩形）取最近的显示器。</summary>
    public static DisplayGeometry ForDipRect(Rect rect)
    {
        if (rect.IsEmpty) return Primary;
        try
        {
            // 先用系统缩放把 DIP 粗算成物理坐标，只为确定“落在哪块屏”，不要求精确。
            double scale = NativeMethods.GetDpiForSystem() / 96.0;
            if (!double.IsFinite(scale) || scale <= 0) scale = 1;
            var physical = new NativeMethods.RECT
            {
                Left = (int)Math.Round(rect.Left * scale),
                Top = (int)Math.Round(rect.Top * scale),
                Right = (int)Math.Round(rect.Right * scale),
                Bottom = (int)Math.Round(rect.Bottom * scale)
            };
            var monitor = NativeMethods.MonitorFromRect(ref physical, NativeMethods.MONITOR_DEFAULTTONEAREST);
            return ForMonitor(monitor);
        }
        catch
        {
            return Primary;
        }
    }

    private static DisplayGeometry ForMonitor(IntPtr monitor)
    {
        var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info))
            return Primary;

        double scale = 1;
        try
        {
            if (NativeMethods.GetDpiForMonitor(monitor, NativeMethods.MDT_EFFECTIVE_DPI, out uint dx, out _) == 0
                && dx > 0)
                scale = dx / 96.0;
        }
        catch { }
        if (!double.IsFinite(scale) || scale <= 0) scale = 1;

        var bounds = ToDip(info.rcMonitor, scale);
        var work = ToDip(info.rcWork, scale);
        if (work.Width <= 0 || work.Height <= 0) work = bounds;
        return new DisplayGeometry(bounds, work, scale, DetectRefreshRate());
    }

    private static Rect ToDip(NativeMethods.RECT rect, double scale)
        => new(rect.Left / scale, rect.Top / scale, rect.Width / scale, rect.Height / scale);

    /// <summary>
    /// 当前桌面刷新率（Hz）。
    /// 用 <c>GetDeviceCaps(VREFRESH)</c>：不需要 DEVMODE 结构体，
    /// 也不依赖显卡驱动的扩展接口；取不到时按 60 处理。
    ///
    /// 注意：这是**当前**刷新率。开了“动态刷新率（DRR）”的机器在桌面静止时会自动降到
    /// 60Hz 甚至更低，因此动画帧率不能只看这个值——见 <see cref="DetectMaxRefreshRate"/>。
    /// </summary>
    public static int DetectRefreshRate()
    {
        try
        {
            var dc = NativeMethods.GetDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return 60;
            try
            {
                int hz = NativeMethods.GetDeviceCaps(dc, NativeMethods.VREFRESH);
                // 0/1 是“硬件默认”，不是真实刷新率；超出常规范围也按 60 处理。
                return hz is >= 30 and <= 480 ? hz : 60;
            }
            finally
            {
                NativeMethods.ReleaseDC(IntPtr.Zero, dc);
            }
        }
        catch
        {
            return 60;
        }
    }

    /// <summary>
    /// 这块屏**支持的最高**刷新率（v1.9.0）。
    ///
    /// 为什么需要：Windows 11 的“动态刷新率”会在静态画面时把面板降到 60Hz，
    /// 这时 <see cref="DetectRefreshRate"/> 只能读到 60，动画就会按 60fps 采样，
    /// 在一台 165Hz 的机器上手感明显偏顿。这里枚举该分辨率下的所有显示模式，
    /// 取 <c>dmDisplayFrequency</c> 的最大值，得到“面板本身能跑多快”。
    ///
    /// 实现要点：
    ///  - 只在**同分辨率、同色深**的模式里比较，避免把 720p 的 240Hz 当成 4K 的上限；
    ///  - 枚举到的 0/1 是“硬件默认”，直接跳过；
    ///  - 任何一步失败都退回当前刷新率，绝不返回 0。
    /// </summary>
    public static int DetectMaxRefreshRate()
    {
        int current = DetectRefreshRate();
        try
        {
            var currentMode = new NativeMethods.DEVMODE
            {
                dmSize = (short)Marshal.SizeOf<NativeMethods.DEVMODE>()
            };
            if (!NativeMethods.EnumDisplaySettings(null, NativeMethods.ENUM_CURRENT_SETTINGS, ref currentMode))
                return current;

            int width = currentMode.dmPelsWidth;
            int height = currentMode.dmPelsHeight;
            int bpp = currentMode.dmBitsPerPel;
            if (width <= 0 || height <= 0) return current;

            int best = current;
            // 显示模式总数通常是几十个；上限 512 只是防御驱动异常返回无穷多条。
            for (int i = 0; i < 512; i++)
            {
                var mode = new NativeMethods.DEVMODE
                {
                    dmSize = (short)Marshal.SizeOf<NativeMethods.DEVMODE>()
                };
                if (!NativeMethods.EnumDisplaySettings(null, i, ref mode)) break;
                if (mode.dmPelsWidth != width || mode.dmPelsHeight != height) continue;
                if (bpp > 0 && mode.dmBitsPerPel > 0 && mode.dmBitsPerPel != bpp) continue;
                if (mode.dmDisplayFrequency is >= 30 and <= 480)
                    best = Math.Max(best, mode.dmDisplayFrequency);
            }
            return Math.Max(best, current);
        }
        catch
        {
            return current;
        }
    }

    /// <summary>
    /// 任务栏在屏幕上的物理矩形；自动隐藏 / 找不到任务栏时返回 null。
    /// </summary>
    public static NativeMethods.RECT? TaskbarRectPhysical()
    {
        try
        {
            var taskbar = NativeMethods.FindWindow(NativeMethods.TaskbarClassName, null);
            if (taskbar == IntPtr.Zero) return null;
            if (!NativeMethods.GetWindowRect(taskbar, out var rect)) return null;
            if (rect.Width < 16 || rect.Height < 16) return null;   // 自动隐藏时只剩一条细边
            return rect;
        }
        catch
        {
            return null;
        }
    }
}
