// 文件：src\DesktopBigFolder\Services\GaussianBlur.cs
// 说明：v1.8.0 展开视图背景的高斯模糊。纯字节数组运算，无 UI 依赖，可直接被 --selftest 验证。

namespace DesktopBigFolder.Services;

/// <summary>
/// 可分离高斯模糊（三次盒式滤波近似）。
///
/// 为什么不用 WPF 的 <c>BlurEffect</c>：
///  - <c>BlurEffect</c> 作用在视觉树上，半径调到 30 时整屏位图每帧重算，展开动画期间会掉帧；
///  - 它的模糊在图像边缘会被裁掉，全屏背景上表现为四周一圈“没糊到”的亮边；
///  - 半径只能在 XAML/代码里改，滑块要实时调节就必须重建 Effect。
/// 这里在交给 <c>Image</c> 之前一次性把位图糊好：只算一次、没有边缘裁切（采样坐标做钳制）、
/// 半径随时可控，代价是每次改半径需要重新生成一次位图（毫秒级）。
///
/// 算法：三次盒式滤波在视觉上等价于一次高斯（中心极限定理），
/// 每次盒式滤波用滑动窗口求和，复杂度与半径无关（O(width×height)）。
/// </summary>
internal static class GaussianBlur
{
    /// <summary>盒式滤波次数。3 次已能让一维阶跃的边缘误差小于 3%。</summary>
    private const int BoxPasses = 3;

    /// <summary>
    /// 把“视觉上的模糊半径”换算成高斯标准差。
    /// 半径 = 模糊扩散到肉眼可见的范围，约等于 2σ，因此 σ = radius / 2。
    /// </summary>
    public static double SigmaFor(double radius) => Math.Max(0, radius) * 0.5;

    /// <summary>
    /// 对 BGRA32 像素做原地模糊（只处理 B/G/R 三个通道，Alpha 保持不变）。
    /// </summary>
    /// <param name="pixels">BGRA32 像素，长度必须 = width × height × 4。</param>
    /// <param name="radius">模糊半径（与 pixels 同单位的像素数）；≤0.2 视为不模糊。</param>
    /// <param name="scratch">
    /// v1.18.0：可选的临时缓冲，长度需 ≥ pixels.Length。
    /// 实时模糊每帧要糊 9 张卡片，若每次都 new 一块同尺寸缓冲，几十 KB 的数组会直接进
    /// 大对象堆，长时间运行会造成明显的内存抖动。由调用方持有一块缓冲反复使用即可。
    /// 传 null 时行为与旧版本完全一致（内部自行分配）。
    /// </param>
    public static void Apply(byte[] pixels, int width, int height, double radius, byte[]? scratch = null)
    {
        if (pixels is null || width <= 0 || height <= 0) return;
        if (pixels.Length < width * height * 4) return;
        if (!double.IsFinite(radius) || radius <= 0.2) return;

        var sizes = BoxSizes(SigmaFor(radius), BoxPasses);
        var temp = scratch is not null && scratch.Length >= pixels.Length
            ? scratch
            : new byte[pixels.Length];
        // 每一轮都做「水平 → temp，垂直 → pixels」的完整往返。
        // 垂直方向不能就地做：滑动窗口在写第 y 行之后还要读第 y−r 行，那一行已被覆盖。
        foreach (int size in sizes)
        {
            int r = Math.Max(0, (size - 1) / 2);
            if (r <= 0) continue;
            BoxHorizontal(pixels, temp, width, height, r);
            BoxVertical(temp, pixels, width, height, r);
        }
    }

    /// <summary>
    /// 计算 N 次盒式滤波的窗口尺寸，使总方差等于 sigma²（Ivan Kutskir 的经典推导）。
    /// </summary>
    public static int[] BoxSizes(double sigma, int passes)
    {
        passes = Math.Max(1, passes);
        var sizes = new int[passes];
        if (!double.IsFinite(sigma) || sigma <= 0)
        {
            for (int i = 0; i < passes; i++) sizes[i] = 1;
            return sizes;
        }

        double idealWidth = Math.Sqrt(12 * sigma * sigma / passes + 1);
        int lower = (int)Math.Floor(idealWidth);
        if (lower % 2 == 0) lower--;              // 窗口必须是奇数，中心才能对齐像素
        if (lower < 1) lower = 1;
        int upper = lower + 2;

        double idealCount = (12 * sigma * sigma - passes * lower * lower - 4 * passes * lower - 3 * passes)
                            / (-4.0 * lower - 4);
        int lowerCount = (int)Math.Round(idealCount);

        for (int i = 0; i < passes; i++)
            sizes[i] = i < lowerCount ? lower : upper;
        return sizes;
    }

    private static void BoxHorizontal(byte[] src, byte[] dst, int width, int height, int radius)
    {
        double inv = 1.0 / (2 * radius + 1);
        for (int y = 0; y < height; y++)
        {
            int row = y * width * 4;
            for (int c = 0; c < 3; c++)
            {
                int sum = 0;
                for (int k = -radius; k <= radius; k++)
                    sum += src[row + Math.Clamp(k, 0, width - 1) * 4 + c];

                for (int x = 0; x < width; x++)
                {
                    dst[row + x * 4 + c] = (byte)(sum * inv + 0.5);
                    int add = Math.Clamp(x + radius + 1, 0, width - 1);
                    int sub = Math.Clamp(x - radius, 0, width - 1);
                    sum += src[row + add * 4 + c] - src[row + sub * 4 + c];
                }
            }
            // Alpha 直接拷贝（背景位图恒不透明，模糊 Alpha 只会带来半透明脏边）。
            for (int x = 0; x < width; x++)
                dst[row + x * 4 + 3] = src[row + x * 4 + 3];
        }
    }

    private static void BoxVertical(byte[] src, byte[] dst, int width, int height, int radius)
    {
        double inv = 1.0 / (2 * radius + 1);
        int stride = width * 4;
        for (int x = 0; x < width; x++)
        {
            int col = x * 4;
            for (int c = 0; c < 3; c++)
            {
                int sum = 0;
                for (int k = -radius; k <= radius; k++)
                    sum += src[Math.Clamp(k, 0, height - 1) * stride + col + c];

                for (int y = 0; y < height; y++)
                {
                    dst[y * stride + col + c] = (byte)(sum * inv + 0.5);
                    int add = Math.Clamp(y + radius + 1, 0, height - 1);
                    int sub = Math.Clamp(y - radius, 0, height - 1);
                    sum += src[add * stride + col + c] - src[sub * stride + col + c];
                }
            }
        }
    }
}
