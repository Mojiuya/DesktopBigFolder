// 文件：src\DesktopBigFolder\Services\ScreenCapture.cs
// 说明：用 GDI 抓取屏幕上的一块矩形（用于展开背景的任务栏截图与壁纸校准）。
//       只读取本机屏幕像素，不落盘、不上传。

using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Native;

namespace DesktopBigFolder.Services;

/// <summary>
/// 屏幕矩形捕获。
///
/// 为什么不引入 System.Drawing：本项目是纯 WPF 单文件发布，
/// <c>Graphics.CopyFromScreen</c> 会额外带入 GDI+ 依赖；这里直接 BitBlt 到 DIB，
/// 输出 BGRA32 交给 <see cref="BitmapSource"/>，与 WPF 像素格式天然一致。
/// </summary>
internal static class ScreenCapture
{
    /// <summary>
    /// 抓取物理像素矩形，返回 BGRA32 像素（自上而下排列）。
    /// 失败（受保护内容、无桌面会话、尺寸非法）返回 null，调用方退回不模糊。
    /// </summary>
    public static byte[]? CaptureBgra(int x, int y, int width, int height, out int stride)
    {
        stride = 0;
        if (width <= 0 || height <= 0) return null;

        IntPtr screenDc = IntPtr.Zero;
        try
        {
            screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return null;
            return CaptureBgraFrom(screenDc, x, y, width, height, out stride);
        }
        finally
        {
            if (screenDc != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>
    /// 从指定 DC 抓取像素（内部复用）。坐标相对该 DC 原点。
    ///
    /// v1.20.0：<paramref name="captureLayered"/>=false 时不带 <c>CAPTUREBLT</c>。
    /// 从壁纸层窗口自己的 DC 抓取时必须这样——要的是该窗口绘制的内容，
    /// 带上 CAPTUREBLT 会把桌面合成结果（含其它分层窗口）一起抓进来。
    /// </summary>
    internal static byte[]? CaptureBgraFrom(IntPtr sourceDc, int x, int y, int width, int height,
        out int stride, bool captureLayered = true)
    {
        stride = 0;
        if (sourceDc == IntPtr.Zero || width <= 0 || height <= 0) return null;

        IntPtr memoryDc = IntPtr.Zero;
        IntPtr bitmap = IntPtr.Zero;
        IntPtr previous = IntPtr.Zero;
        try
        {
            memoryDc = NativeMethods.CreateCompatibleDC(sourceDc);
            bitmap = NativeMethods.CreateCompatibleBitmap(sourceDc, width, height);
            if (memoryDc == IntPtr.Zero || bitmap == IntPtr.Zero) return null;

            previous = NativeMethods.SelectObject(memoryDc, bitmap);
            uint rop = NativeMethods.SRCCOPY | (captureLayered ? NativeMethods.CAPTUREBLT : 0u);
            bool copied = NativeMethods.BitBlt(memoryDc, 0, 0, width, height, sourceDc, x, y, rop);
            if (!copied) return null;

            var info = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = width,
                    // 负高度 = 自上而下的行序，与 WPF 的 BGRA32 期望一致。
                    biHeight = -height,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };

            int rowBytes = width * 4;
            var buffer = new byte[rowBytes * height];
            int lines = NativeMethods.GetDIBits(memoryDc, bitmap, 0, (uint)height, buffer,
                ref info, NativeMethods.DIB_RGB_COLORS);
            if (lines == 0) return null;

            stride = rowBytes;
            return buffer;
        }
        catch (Exception ex)
        {
            LogService.Warn($"窗口像素捕获失败：{ex.GetType().Name}");
            return null;
        }
        finally
        {
            if (memoryDc != IntPtr.Zero && previous != IntPtr.Zero)
                NativeMethods.SelectObject(memoryDc, previous);
            if (bitmap != IntPtr.Zero) NativeMethods.DeleteObject(bitmap);
            if (memoryDc != IntPtr.Zero) NativeMethods.DeleteDC(memoryDc);
        }
    }

    /// <summary>抓取物理矩形并封装成可冻结的位图；DPI 传 96 表示按 1:1 物理像素使用。</summary>
    public static BitmapSource? Capture(int x, int y, int width, int height)
    {
        var pixels = CaptureBgra(x, y, width, height, out int stride);
        if (pixels is null) return null;
        try
        {
            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex)
        {
            LogService.Warn($"截图位图创建失败：{ex.GetType().Name}");
            return null;
        }
    }
}
