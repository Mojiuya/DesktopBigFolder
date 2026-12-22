// 文件：src\DesktopBigFolder\Services\WallpaperSurface.cs
// 说明：v1.20.0 桌面壁纸层的「真实渲染像素」来源。

using System.Text;
using DesktopBigFolder.Native;

namespace DesktopBigFolder.Services;

/// <summary>
/// 取屏幕上真实显示的壁纸像素，作为静态模糊与展开背景的唯一像素源。
///
/// 为什么不再读壁纸文件：
///   Windows 显示的不一定是注册表里那个文件。本机实测
///   <c>HKCU\Control Panel\Desktop\WallPaper</c> 指向 A（暖黄），屏幕实际显示 B（冷蓝），
///   <c>TranscodedWallpaper</c> 也停在 A，而同一注册表下还有第二个键「壁纸」指向一个
///   已被删除的文件。只要“文件 ≠ 屏幕”，把 cover 与偏移推算得再准都对不上。
///
/// 直接取像素就不存在推算：抓到的就是屏幕画面，坐标即屏幕坐标。
///
/// 窗口结构随 shell 版本变化：
///   Win11 24H2+（本机 build 26300）：<c>SHELLDLL_DefView</c> 是 Progman 的直接子窗口；
///   更早的版本：<c>SHELLDLL_DefView</c> 挂在某个 WorkerW 下。
/// 注意 Progman **自身**的 DC 抓出来是纯黑（实测唯一色 1），必须取 DefView 本身。
/// </summary>
internal static class WallpaperSurface
{
    /// <summary>指纹采样块边长（像素）。太小易被压缩噪声带偏，太大则每次调用变慢。</summary>
    private const int FingerprintSize = 64;

    /// <summary>一次成功抓取的结果（BGRA32，自上而下）。</summary>
    internal sealed record Capture(byte[] Pixels, int Width, int Height, int Stride);

    /// <summary>抓主屏从 (0,0) 开始的整块像素。失败时 <paramref name="reason"/> 给出可读原因。</summary>
    public static Capture? TryCapture(int width, int height, out string reason)
        => TryCaptureRegion(0, 0, width, height, out reason);

    /// <summary>
    /// 抓壁纸层的一块区域。<paramref name="x"/>/<paramref name="y"/> 是屏幕物理坐标，
    /// 原点为主屏左上角。
    /// </summary>
    public static Capture? TryCaptureRegion(int x, int y, int width, int height, out string reason)
    {
        reason = string.Empty;
        if (width <= 0 || height <= 0 || x < 0 || y < 0)
        {
            reason = "尺寸或坐标非法";
            return null;
        }

        var target = FindWallpaperWindow(out reason);
        if (target == IntPtr.Zero) return null;

        IntPtr dc = IntPtr.Zero;
        try
        {
            if (!NativeMethods.GetWindowRect(target, out var rect) ||
                rect.Width < x + width || rect.Height < y + height)
            {
                reason = $"壁纸层尺寸不足（窗口 {rect.Width}×{rect.Height}，需要 {x + width}×{y + height}）";
                return null;
            }

            // GetDC 给的是客户区 DC，原点在客户区左上角；DefView 无边框，客户区即屏幕区。
            dc = NativeMethods.GetDC(target);
            if (dc == IntPtr.Zero)
            {
                reason = "GetDC 失败";
                return null;
            }

            // 这里**不加** CAPTUREBLT：要的是该窗口自己画的内容，不是屏幕合成结果。
            var pixels = ScreenCapture.CaptureBgraFrom(dc, x, y, width, height,
                out int stride, captureLayered: false);
            if (pixels is null)
            {
                reason = "BitBlt/GetDIBits 失败";
                return null;
            }

            if (IsBlank(pixels))
            {
                // DWM 允许拒绝这类拷贝（返回全黑）；BingWallpaper 同样以“采样全同色”判失败。
                reason = "抓取结果为空（DWM 拒绝或壁纸层未绘制）";
                return null;
            }

            return new Capture(pixels, width, height, stride);
        }
        catch (Exception ex)
        {
            reason = $"异常 {ex.GetType().Name}";
            return null;
        }
        finally
        {
            if (dc != IntPtr.Zero) NativeMethods.ReleaseDC(target, dc);
        }
    }

    /// <summary>
    /// 屏幕像素指纹：抓主屏中心一小块做哈希。
    ///
    /// 为什么需要它：用户的壁纸软件换图时**并不改注册表**（实测 04:19 之后注册表没变，
    /// 屏幕却已经换了一张），因此 <see cref="WallpaperWatcher"/> 不能作为卡片的刷新依据。
    /// 中心区域既避开桌面图标，也避开任务栏与多数窗口标题区。
    /// </summary>
    public static string Fingerprint()
    {
        int screenWidth = Math.Max(1, NativeMethods.GetSystemMetrics(0));
        int screenHeight = Math.Max(1, NativeMethods.GetSystemMetrics(1));
        int x = Math.Max(0, screenWidth / 2 - FingerprintSize / 2);
        int y = Math.Max(0, screenHeight / 2 - FingerprintSize / 2);

        var capture = TryCaptureRegion(x, y, FingerprintSize, FingerprintSize, out _);
        if (capture is null) return "unavailable";

        // FNV-1a：按字节哈希，不关心颜色通道语义。
        ulong hash = 14695981039346656037UL;
        var pixels = capture.Pixels;
        for (int i = 0; i < pixels.Length; i++)
        {
            hash ^= pixels[i];
            hash *= 1099511628211UL;
        }
        return hash.ToString("x16");
    }

    /// <summary>找真正绘制壁纸的那个窗口：返回 DefView 本身，而不是它的父窗口。</summary>
    private static IntPtr FindWallpaperWindow(out string reason)
    {
        reason = string.Empty;

        // ① Win11 24H2 及以后：DefView 是 Progman 的直接子窗口。
        var progman = NativeMethods.FindWindow("Progman", null);
        if (progman != IntPtr.Zero)
        {
            var defView = NativeMethods.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView != IntPtr.Zero) return defView;
        }

        // ② 旧版：DefView 挂在某个顶层 WorkerW 下。按类名找不可靠，改为“谁持有这个子窗口”。
        IntPtr found = IntPtr.Zero;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            var child = NativeMethods.FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (child != IntPtr.Zero)
            {
                found = child;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        if (found != IntPtr.Zero) return found;

        // ③ 兜底：可见且足够大的 WorkerW。
        var className = new StringBuilder(64);
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            className.Clear();
            NativeMethods.GetClassName(hwnd, className, className.Capacity);
            if (className.ToString() != "WorkerW") return true;
            if (!NativeMethods.IsWindowVisible(hwnd)) return true;
            if (!NativeMethods.GetWindowRect(hwnd, out var rect)) return true;
            if (rect.Width < 640 || rect.Height < 480) return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        if (found != IntPtr.Zero) return found;

        reason = "找不到壁纸层窗口（Progman / SHELLDLL_DefView / WorkerW）";
        return IntPtr.Zero;
    }

    /// <summary>抓取结果是否“没有内容”：≥95% 全黑，或整体方差极小（纯色）。</summary>
    private static bool IsBlank(byte[] pixels)
    {
        int total = pixels.Length / 4;
        if (total < 16) return true;

        int step = Math.Max(1, total / 4096);
        int samples = 0, dark = 0;
        double sum = 0, sumSquares = 0;
        for (int i = 0; i < total; i += step)
        {
            int offset = i * 4;
            int b = pixels[offset], g = pixels[offset + 1], r = pixels[offset + 2];
            if (r < 10 && g < 10 && b < 10) dark++;
            double luminance = (r + g + b) / 3.0;
            sum += luminance;
            sumSquares += luminance * luminance;
            samples++;
        }
        if (samples == 0) return true;
        if (dark >= samples * 0.95) return true;

        double mean = sum / samples;
        double variance = sumSquares / samples - mean * mean;
        return variance < 1.0;
    }
}
