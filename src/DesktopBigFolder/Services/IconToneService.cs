// 文件：src\DesktopBigFolder\Services\IconToneService.cs
// 说明：从图标里提取“主色”与“填充度”（v1.10.0）。
//
//       解决什么问题：遮罩是把图标裁成统一形状，可有些图标的轮廓本来就不满
//       （文档、圆形徽标、只有一条细线的快捷方式），裁出来中间是空的，
//       底下的壁纸会透出来，看着像“没填满”。
//       这里给这类图标补一块“主色底”：颜色取自图标本身的主色调，
//       于是补出来的底色和图标是一家人，而不是随手刷一块灰。
//
//       只读已经加载到内存里的图标位图（96×96），不读文件、不联网。

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Models;

namespace DesktopBigFolder.Services;

/// <summary>图标的主色分析结果。</summary>
/// <param name="Dominant">主色（已做亮度/饱和度收敛，保证在任何主题下都压得住）。</param>
/// <param name="Coverage">相对遮罩形状的填充度：1 = 铺满，0 = 全透明。</param>
/// <param name="NeedsBackdrop">是否需要补一块主色底（填充度不足时）。</param>
public readonly record struct IconTone(Color Dominant, double Coverage, bool NeedsBackdrop);

/// <summary>
/// 图标主色提取与填充度判定。纯计算，可直接被 --selftest 覆盖（传入构造好的位图即可）。
/// </summary>
internal static class IconToneService
{
    /// <summary>
    /// “遮罩里还空着多少”的容忍上限；超过就补一块主色底。
    ///
    /// v1.13.3 起改用**形状对齐**的度量（见 <see cref="HoleRatio"/>）：
    /// 只统计“在遮罩形状之内、但图标是透明的”那部分面积，
    /// 于是“圆形图标 + 圆形遮罩”几乎为 0（不补底），
    /// 而“圆形图标 + 超椭圆遮罩”会剩下四个角的月牙（约 10%），一定会补底。
    ///
    /// 旧的面积比值法做不到这件事：它拿“图标实心面积 / 遮罩面积”，
    /// 圆形图标恰好卡在 0.91~0.95 之间，抗锯齿一抖动就翻过门槛，
    /// 于是同一批圆形图标里有的补了底、有的没补——就是用户看到的“没正确应用遮罩”。
    ///
    /// 0.12 这个数来自实测：圆形图标放在**圆形**遮罩里只剩 0.098 的细边（不该补底），
    /// 放在**超椭圆**遮罩里剩 0.161 的四个角（必须补底），门槛卡在两者之间。
    /// </summary>
    public const double BackdropThreshold = 0.12;

    /// <summary>补底时图标缩到遮罩内边长的这个比例，留出阴影与底色的呼吸空间。</summary>
    public const double BackdropGlyphScale = 0.78;

    /// <summary>统计用的缩略尺寸：96×96 缩到 32×32，够用且几乎不花时间。</summary>
    private const int SampleSize = 32;

    /// <summary>主色亮度下限/上限：太低在深色卡片上糊成一团，太高又会把白图标吃掉。</summary>
    private const double MinValue = 0.24;
    private const double MaxValue = 0.72;

    /// <summary>主色饱和度下限：太淡的颜色补在图标后面像一块脏印子。</summary>
    private const double MinSaturation = 0.34;

    /// <summary>找不到主色（纯透明/单色图）时的兜底色：与窗口强调色的蓝同一色系。</summary>
    public static readonly Color FallbackColor = Color.FromRgb(0x3A, 0x7B, 0xD5);

    private static readonly Dictionary<BitmapSource, (Color Dominant, byte[] Alpha)> Cache =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>每种遮罩形状的 32×32 覆盖率模板（0 = 形状外，255 = 形状内），只算一次。</summary>
    private static readonly Dictionary<IconMask, byte[]> ShapeTemplates = new();

    private const int CacheCapacity = 256;

    /// <summary>分析一个图标；<paramref name="icon"/> 为 null 时给出兜底色。</summary>
    public static IconTone Analyze(BitmapSource? icon, IconMask mask)
    {
        if (icon is null) return new IconTone(FallbackColor, 0, mask != IconMask.None);

        if (!Cache.TryGetValue(icon, out var cached))
        {
            cached = Compute(icon);
            if (Cache.Count >= CacheCapacity) Cache.Clear();
            Cache[icon] = cached;
        }

        if (mask == IconMask.None)
        {
            // 不遮罩就无所谓“填不填满”，永远不补底。
            return new IconTone(cached.Dominant, 1, false);
        }

        // 缓存的是图标本身的 32×32 alpha 图，遮罩相关的那一步每次现算——
        // 同一张图标在不同遮罩下洞的位置完全不同，缓存最终结论会算错。
        double holes = HoleRatio(cached.Alpha, mask);
        return new IconTone(cached.Dominant, Math.Clamp(1 - holes, 0, 1), holes > BackdropThreshold);
    }

    /// <summary>
    /// 遮罩之内、图标却透明的面积占比（0 = 严丝合缝铺满，1 = 全空）。
    ///
    /// 这是判定“要不要补底”的核心：只有在遮罩**内部**的空白才需要一块底色去填，
    /// 遮罩之外的空白（圆形图标四角之于圆形遮罩）本来就会被裁掉，不算洞。
    /// </summary>
    internal static double HoleRatio(byte[] alpha, IconMask mask)
    {
        var template = ShapeTemplate(mask);
        if (template.Length != alpha.Length || template.Length == 0) return 1;

        double maskArea = 0, hole = 0;
        for (int i = 0; i < template.Length; i++)
        {
            int coverage = template[i];
            if (coverage == 0) continue;
            maskArea += coverage;
            hole += coverage * (255 - alpha[i]) / 255.0;
        }
        return maskArea <= 0 ? 1 : Math.Clamp(hole / maskArea, 0, 1);
    }

    /// <summary>把遮罩几何光栅化成 32×32 覆盖率模板（形状只有 5 种，算一次就够）。</summary>
    private static byte[] ShapeTemplate(IconMask mask)
    {
        if (ShapeTemplates.TryGetValue(mask, out var cached)) return cached;

        var template = new byte[SampleSize * SampleSize];
        var geometry = IconMaskGeometry.Build(mask, SampleSize);
        if (geometry is not null)
        {
            for (int y = 0; y < SampleSize; y++)
            {
                for (int x = 0; x < SampleSize; x++)
                {
                    // 以像素中心取样；FillContains 用的是同一份几何，和屏幕上画的完全一致。
                    template[y * SampleSize + x] = geometry.FillContains(new Point(x + 0.5, y + 0.5))
                        ? (byte)255
                        : (byte)0;
                }
            }
        }
        ShapeTemplates[mask] = template;
        return template;
    }

    /// <summary>清空缓存（图标服务重建时调用，避免位图被长期持有）。</summary>
    public static void Clear() => Cache.Clear();

    /// <summary>按主色生成补底画刷：上浅下深一点，避免整块死板的纯色。</summary>
    public static Brush CreateBackdropBrush(Color dominant)
    {
        Color top = Lighten(dominant, 0.12);
        Color bottom = Darken(dominant, 0.16);
        var brush = new LinearGradientBrush(top, bottom, 90);
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }

    private static (Color Dominant, byte[] Alpha) Compute(BitmapSource icon)
    {
        try
        {
            var sample = Downsample(icon, SampleSize);
            int width = sample.PixelWidth;
            int height = sample.PixelHeight;
            if (width < 1 || height < 1) return (FallbackColor, Array.Empty<byte>());

            int stride = width * 4;
            var pixels = new byte[stride * height];
            sample.CopyPixels(pixels, stride, 0);

            int total = width * height;
            var alphaMap = new byte[total];

            // 直方图：每通道压到 32 级。桶内记数 + 累加颜色，取最大桶的均值作为主色。
            var counts = new Dictionary<int, int>(256);
            var sums = new Dictionary<int, (long B, long G, long R)>(256);
            long allB = 0, allG = 0, allR = 0;
            int counted = 0;

            for (int i = 0; i + 3 < pixels.Length; i += 4)
            {
                byte b = pixels[i], g = pixels[i + 1], r = pixels[i + 2], a = pixels[i + 3];
                // v1.13.3：保留整张 alpha 图，后面按“遮罩内还有多少透明”判定要不要补底。
                alphaMap[(i / 4)] = a;
                if (a < 32) continue;
                if (a < 64) continue;

                int max = Math.Max(r, Math.Max(g, b));
                int min = Math.Min(r, Math.Min(g, b));
                // 近黑（描边/阴影）与近白低饱和（白底、白图标）不代表“主色”，排除掉。
                if (max < 26) continue;
                if (min > 235 && max - min < 18) continue;

                int key = ((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3);
                counts[key] = counts.GetValueOrDefault(key) + 1;
                var sum = sums.GetValueOrDefault(key);
                sums[key] = (sum.B + b, sum.G + g, sum.R + r);
                allB += b; allG += g; allR += r;
                counted++;
            }

            if (counted == 0)
            {
                // 整张图都是黑/白（例如纯白线条图标）：退回统一的兜底色。
                return (FallbackColor, alphaMap);
            }

            int bestKey = -1, bestCount = 0;
            foreach (var pair in counts)
            {
                if (pair.Value <= bestCount) continue;
                bestKey = pair.Key;
                bestCount = pair.Value;
            }

            Color dominant;
            if (bestCount < counted * 0.06 || bestKey < 0)
            {
                dominant = Color.FromRgb((byte)(allR / counted), (byte)(allG / counted), (byte)(allB / counted));
            }
            else
            {
                var sum = sums[bestKey];
                dominant = Color.FromRgb((byte)(sum.R / bestCount), (byte)(sum.G / bestCount), (byte)(sum.B / bestCount));
            }

            dominant = Normalize(dominant);
            return (dominant, alphaMap);
        }
        catch (Exception ex)
        {
            LogService.Warn($"图标主色提取失败：{ex.GetType().Name}");
            return (FallbackColor, Array.Empty<byte>());
        }
    }

    /// <summary>亮度/饱和度收敛：保证补出来的底色在浅色卡片上不刺眼、深色卡片上不发糊。</summary>
    internal static Color Normalize(Color color)
    {
        RgbToHsv(color, out double hue, out double saturation, out double value);
        saturation = Math.Clamp(saturation, MinSaturation, 0.85);
        value = Math.Clamp(value, MinValue, MaxValue);
        return HsvToRgb(hue, saturation, value);
    }

    private static BitmapSource Downsample(BitmapSource icon, int size)
    {
        double scale = Math.Min(size / (double)icon.PixelWidth, size / (double)icon.PixelHeight);
        BitmapSource scaled = icon;
        if (scale > 0 && scale < 1)
        {
            var transform = new TransformedBitmap(icon, new ScaleTransform(scale, scale));
            transform.Freeze();
            scaled = transform;
        }

        var converted = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
        converted.Freeze();
        return converted;
    }

    internal static void RgbToHsv(Color color, out double hue, out double saturation, out double value)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        hue = 0;
        if (delta > 1e-6)
        {
            if (max == r) hue = 60 * (((g - b) / delta) % 6);
            else if (max == g) hue = 60 * ((b - r) / delta + 2);
            else hue = 60 * ((r - g) / delta + 4);
        }
        if (hue < 0) hue += 360;
        saturation = max <= 0 ? 0 : delta / max;
        value = max;
    }

    internal static Color HsvToRgb(double hue, double saturation, double value)
    {
        hue = ((hue % 360) + 360) % 360;
        saturation = Math.Clamp(saturation, 0, 1);
        value = Math.Clamp(value, 0, 1);

        double c = value * saturation;
        double x = c * (1 - Math.Abs((hue / 60) % 2 - 1));
        double m = value - c;
        (double r, double g, double b) = hue switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        return Color.FromRgb(
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255));
    }

    private static Color Lighten(Color color, double amount)
        => Color.FromRgb(
            (byte)Math.Round(color.R + (255 - color.R) * amount),
            (byte)Math.Round(color.G + (255 - color.G) * amount),
            (byte)Math.Round(color.B + (255 - color.B) * amount));

    private static Color Darken(Color color, double amount)
        => Color.FromRgb(
            (byte)Math.Round(color.R * (1 - amount)),
            (byte)Math.Round(color.G * (1 - amount)),
            (byte)Math.Round(color.B * (1 - amount)));
}
