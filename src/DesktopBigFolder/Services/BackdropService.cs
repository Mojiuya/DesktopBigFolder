// 文件：src\DesktopBigFolder\Services\BackdropService.cs
// 说明：为全屏沉浸展开视图合成“整屏画面”（壁纸 + 任务栏）并做一次高斯模糊。
//       只读取当前桌面壁纸文件与任务栏那一块屏幕像素，不读取、不上传任何文件内容。

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Native;

namespace DesktopBigFolder.Services;

/// <summary>
/// 展开视图的背景来源（v1.8.1：整屏一次合成、一次模糊）。
///
/// v1.8.0 的做法是两个彼此独立的来源：
///   ① 桌面 = 解码壁纸文件 → 在“半屏宽”的中间图上模糊 → 放大铺满；
///   ② 任务栏 = BitBlt 抓 Shell_TrayWnd → 在 1:1 物理像素上模糊 → 贴回原位。
/// 两段的**内容来源**与**采样比例**都不同，拼在屏幕上就是一条硬邦邦的分界线
/// （桌面段是壁纸的模糊，任务栏段是任务栏的模糊，两侧颜色与细节密度都不一样）。
///
/// v1.8.1 改为一整张图：
///   1. 在同一个坐标系里合成“整屏画面”：壁纸按 UniformToFill 铺满整屏，
///      任务栏（需要时）按它在屏幕上的真实矩形叠上去；
///   2. 只做**一次**高斯模糊；
///   3. 结果作为一张位图交给 Image 铺满整屏——画面上不存在第二条边界。
/// 任务栏需要保持清晰时，改为模糊后再把任务栏的原始截图叠回去（像素级 1:1），
/// 于是背景是连续的模糊画面，任务栏则与展开前完全一致。
/// </summary>
internal static class BackdropService
{
    private const int SPI_GETDESKWALLPAPER = 0x0073;
    private const int MaxPath = 1024;

    /// <summary>合成分辨率的下限与上限（像素宽）。上限保证 4K 屏不会每次都处理 800 万像素。</summary>
    private const int MinWorkWidth = 480;
    private const int MaxWorkWidth = 1280;

    /// <summary>
    /// v1.13.0：“不模糊”时的合成分辨率上限。
    ///
    /// 模糊半径 &gt; 0 时半分辨率完全够用（糊过之后看不出像素）；
    /// 但半径为 0 时半分辨率图被 Image 拉伸到整屏，本身就是一次双线性放大——
    /// 用户把滑块拖到 0 想要的是**清晰壁纸**，看到的却是一张软掉的图。
    /// 因此 0 半径改按物理分辨率合成，并放开上限到 4096。
    /// </summary>
    private const int MaxSharpWidth = 4096;

    /// <summary>模糊半径低于该值视为“不模糊”（与 <see cref="GaussianBlur"/> 的门槛一致）。</summary>
    public const double BlurThreshold = 0.2;

    /// <summary>这个半径下是否需要模糊。false 时背景必须按清晰图生成。</summary>
    public static bool NeedsBlur(double blurRadiusDip)
        => double.IsFinite(blurRadiusDip) && blurRadiusDip > BlurThreshold;

    /// <summary>合成好的一帧整屏画面（模糊前的 BGRA 像素）。</summary>
    private sealed class Frame
    {
        public byte[] Pixels = Array.Empty<byte>();
        public int Width;
        public int Height;
        public Rect Bounds = Rect.Empty;
    }

    // ---- 缓存 ----
    // 展开视图一旦显示就盖住了整屏，再也抓不到“展开前”的像素；
    // 而托盘滑块允许在视图打开期间改半径，所以把“抓一次 / 合成一次”与“模糊一次”拆开。
    private static Rect _cachedBounds = Rect.Empty;
    private static BitmapSource? _wallpaper;
    private static bool _wallpaperTried;
    private static Frame? _framePlain;          // 只有壁纸（半分辨率，供模糊用）
    private static Frame? _frameWithTaskbar;    // 壁纸 + 任务栏（半分辨率，供模糊用）
    private static Frame? _frameSharpPlain;     // 只有壁纸（物理分辨率，半径 0 时用）
    private static Frame? _frameSharpWithTaskbar;

    private static BitmapSource? _taskbarShot;  // 任务栏原始截图（未模糊、1:1 物理像素）
    private static Rect _taskbarRectDip = Rect.Empty;
    private static bool _taskbarTried;

    // ---- v1.16.0：最终结果缓存 ----
    // 以前每次展开都 ClearCache() 重算整屏模糊（解码壁纸 + 抓 Progman 配准 + 合成 + 高斯），
    // 全部在 UI 线程，用户感受到的就是"每次点开都要卡一下"。
    // 现在把「几何 + 半径 + 任务栏开关 + 壁纸代数」作为 key，命中就直接返回同一张冻结位图；
    // 收起时只释放物理分辨率的中间帧（几十 MB），保留这张半分辨率结果（约 8 MB）。
    private readonly record struct ResultKey(Rect Bounds, double Radius, bool BlurTaskbar, int WallpaperGen);
    private static ResultKey? _resultKey;
    private static BackdropResult? _result;
    private static int _wallpaperGen;

    // v1.11.0：壁纸放置校准的平移量（DIP）。见 WallpaperAlignment 的说明——
    // 系统对“填充”的排布不一定等于“居中裁切”，用一次配准把差值补上，
    // 模糊层才会与真实壁纸严格对齐。
    private static double _offsetX;
    private static double _offsetY;
    private static bool _calibrationTried;
    private static DateTime _lastCalibrationUtc;

    /// <summary>校准重试间隔：失败后至少隔这么久再试，避免每次刷新都抓屏。</summary>
    private static readonly TimeSpan CalibrationRetryInterval = TimeSpan.FromSeconds(5);

    /// <summary>
    /// v1.11.0：由宿主注入“当前所有卡片在屏幕上的矩形（DIP）”。
    /// 校准时用来排除卡片自身——卡片的纯色表面也是平滑区域，若不排除会把配准带偏。
    /// 未注入（或返回空）时不做排除，适用于卡片尚未创建的场景。
    /// </summary>
    public static Func<IReadOnlyList<Rect>>? CardsProvider { get; set; }

    /// <summary>展开视图的一套背景：整屏模糊图 +（可选）1:1 清晰任务栏。</summary>
    internal sealed record BackdropResult(BitmapSource? Image, BitmapSource? Taskbar, Rect TaskbarRect);

    /// <summary>视图收起后清空缓存：下次展开重新解码壁纸、重新抓任务栏。</summary>
    public static void ClearCache()
    {
        _cachedBounds = Rect.Empty;
        _wallpaper = null;
        _wallpaperTried = false;
        _framePlain = null;
        _frameWithTaskbar = null;
        _frameSharpPlain = null;
        _frameSharpWithTaskbar = null;
        _taskbarShot = null;
        _taskbarRectDip = Rect.Empty;
        _taskbarTried = false;
        _offsetX = 0;
        _offsetY = 0;
        _calibrationTried = false;
        _lastCalibrationUtc = default;
        // v1.16.0：结果缓存也要一起失效，否则换壁纸后仍会拿到旧图。
        _result = null;
        _resultKey = null;
        _wallpaperGen++;
    }

    /// <summary>
    /// v1.16.0：收起视图时释放「大块中间帧」，但**保留最终模糊图**。
    ///
    /// 物理分辨率的合成帧（4K 下约 33 MB）和任务栏截图收起后不再需要，立即归还；
    /// 半分辨率的最终图（约 8 MB）留着，下次展开直接命中，不再重算整条链路。
    /// 这是"内存"与"每次点开都要等"之间的取舍——8 MB 换秒开。
    /// </summary>
    public static void ReleaseFrames()
    {
        _framePlain = null;
        _frameWithTaskbar = null;
        _frameSharpPlain = null;
        _frameSharpWithTaskbar = null;
        _taskbarShot = null;
        _taskbarRectDip = Rect.Empty;
        _taskbarTried = false;
    }

    /// <summary>
    /// v1.10.0：壁纸变过（换图 / 幻灯片切换 / 动态壁纸换帧）后调用。
    ///
    /// 这里只清“由壁纸派生”的缓存：任务栏截图与显示器几何仍然有效，
    /// 不用重新抓一遍屏幕——换壁纸时界面不该闪，也不该多花一次截图。
    /// </summary>
    public static void InvalidateWallpaper()
    {
        _wallpaper = null;
        _wallpaperTried = false;
        _framePlain = null;
        _frameWithTaskbar = null;
        _frameSharpPlain = null;
        _frameSharpWithTaskbar = null;
        _offsetX = 0;
        _offsetY = 0;
        _calibrationTried = false;
        _lastCalibrationUtc = default;
        // v1.16.0：壁纸换了，最终结果必然过期。
        _result = null;
        _resultKey = null;
        _wallpaperGen++;
    }

    /// <summary>
    /// v1.9.0：展开动画的“清晰底图”——与 <see cref="Create"/> 同一帧画面，但不做模糊。
    ///
    /// 为什么要它：展开时如果整层从全透明淡入，动画头几帧会露出**清晰桌面**，
    /// 看起来就是“屏幕闪一下”。现在首帧就铺满这张清晰图，再让模糊层在它上面淡入，
    /// 屏幕上永远不会出现“真实桌面”的瞬间。
    /// </summary>
    public static BitmapSource? CreateSharp(DisplayGeometry display)
    {
        try
        {
            var frame = Compose(display, withTaskbar: false, sharp: false);
            return frame is null ? null : Render(frame, 0);
        }
        catch (Exception ex)
        {
            LogService.Warn($"生成展开清晰底图失败：{ex.GetType().Name}");
            return null;
        }
    }

    /// <summary>
    /// 生成展开背景。
    /// </summary>
    /// <param name="blurRadiusDip">模糊半径（DIP）。0 = 不模糊。</param>
    /// <param name="display">本次展开所在显示器的几何（整屏 / 缩放）。</param>
    /// <param name="blurTaskbar">true = 任务栏与桌面作为一张图一起模糊；false = 任务栏保持清晰。</param>
    /// <param name="reuseCache">true = 复用展开时抓到的像素，只重做模糊（视图已盖住屏幕时用）。</param>
    public static BackdropResult Create(double blurRadiusDip, DisplayGeometry display,
        bool blurTaskbar, bool reuseCache)
    {
        // v1.16.0：先查「最终结果缓存」。以前这里第一行是 `if (!reuseCache) ClearCache()`，
        // 导致每次展开都重算整屏模糊；现在改成按 key 判断——壁纸、显示器几何、半径、
        // 任务栏开关四者都没变时，直接复用上次那张冻结位图（0 ms）。
        // reuseCache 参数保留只为兼容调用方，实际是否复用由 key 决定。
        var key = NewResultKey(display, blurRadiusDip, blurTaskbar);
        if (_resultKey == key && _result is { } cached) return cached;

        try
        {
            // v1.13.0：半径 0（或接近 0）= 关闭模糊。
            // 此时不但不做高斯，还必须按**物理分辨率**合成，否则半分辨率图被拉伸，
            // 用户看到的就是“关掉模糊还是糊的”。
            bool needsBlur = NeedsBlur(blurRadiusDip);
            if (!needsBlur)
            {
                // 不模糊时任务栏就是“原样清晰的任务栏”，直接合成进同一张图，
                // 不再额外叠一张截图（叠上去也是同样的像素，只会多占显存）。
                var sharpFrame = Compose(display, withTaskbar: true, sharp: true);
                var sharpImage = sharpFrame is null ? null : Render(sharpFrame, 0);
                return Store(new BackdropResult(sharpImage, null, Rect.Empty), display, blurRadiusDip, blurTaskbar);
            }

            var frame = Compose(display, blurTaskbar, sharp: false);
            var image = frame is null ? null : Render(frame, blurRadiusDip);

            // 不模糊任务栏时，任务栏以原始截图叠在模糊背景之上：位置与图标都与展开前一致。
            var taskbar = blurTaskbar ? null : EnsureTaskbarShot(display);
            return Store(new BackdropResult(image, taskbar, taskbar is null ? Rect.Empty : _taskbarRectDip),
                display, blurRadiusDip, blurTaskbar);
        }
        catch (Exception ex)
        {
            LogService.Warn($"生成展开背景失败：{ex.GetType().Name}");
            return new BackdropResult(null, null, Rect.Empty);
        }
    }

    /// <summary>
    /// v1.16.0：把算好的结果连同它的 key 一起记下来。
    /// 注意 key 要在计算**之后**重算——<see cref="Compose"/> 发现显示器几何变化时会
    /// 内部 <see cref="ClearCache"/>，那会让壁纸代数 +1；用旧代数存 key 会导致永远不命中。
    /// </summary>
    private static BackdropResult Store(BackdropResult result, DisplayGeometry display,
        double blurRadiusDip, bool blurTaskbar)
    {
        _result = result;
        _resultKey = NewResultKey(display, blurRadiusDip, blurTaskbar);
        return result;
    }

    private static ResultKey NewResultKey(DisplayGeometry display, double blurRadiusDip, bool blurTaskbar)
        => new(display.BoundsDip, Math.Round(blurRadiusDip, 1), blurTaskbar, _wallpaperGen);

    /// <summary>
    /// v1.16.0：启动后空闲预热一次展开背景。
    ///
    /// 必须在 UI 线程调用——<c>EnsureCalibration</c> 会通过 <see cref="CardsProvider"/>
    /// 读取卡片矩形（UI 对象），后台线程访问会抛跨线程异常。
    /// 调用方应放在启动完成之后、用户尚未开始操作的时段（见 App 里的延迟调度）。
    /// </summary>
    public static bool Prewarm(double blurRadiusDip, DisplayGeometry display, bool blurTaskbar)
    {
        if (_resultKey == NewResultKey(display, blurRadiusDip, blurTaskbar) && _result is not null)
            return true;
        try
        {
            Create(blurRadiusDip, display, blurTaskbar, reuseCache: true);
            return _result is not null;
        }
        catch (Exception ex)
        {
            LogService.Warn($"预热展开背景失败：{ex.GetType().Name}");
            return false;
        }
    }

    // ---------------------------------------------------------------------
    // 合成
    // ---------------------------------------------------------------------

    private static Frame? Compose(DisplayGeometry display, bool withTaskbar, bool sharp)
    {
        var bounds = display.BoundsDip;
        if (bounds.Width < 64 || bounds.Height < 64) return null;

        // 屏幕换了（拖到另一块屏、改了缩放/分辨率）就整体重建。
        if (_cachedBounds != bounds)
        {
            ClearCache();
            _cachedBounds = bounds;
        }

        if (_wallpaper is null && !_wallpaperTried) EnsureWallpaper(display);
        EnsureCalibration(display);

        // 模糊帧（半分辨率）与清晰帧（物理分辨率）是两套缓存：分辨率不同，不能互相复用。
        if (sharp)
        {
            if (!withTaskbar) return _frameSharpPlain ??= BuildFrame(display, null, _offsetX, _offsetY, sharp: true);
            if (_frameSharpWithTaskbar is not null) return _frameSharpWithTaskbar;

            var sharpShot = EnsureTaskbarShot(display);
            if (sharpShot is null)
                return _frameSharpPlain ??= BuildFrame(display, null, _offsetX, _offsetY, sharp: true);

            _frameSharpWithTaskbar = BuildFrame(display, (sharpShot, _taskbarRectDip), _offsetX, _offsetY, sharp: true);
            return _frameSharpWithTaskbar;
        }

        if (!withTaskbar) return _framePlain ??= BuildFrame(display, null, _offsetX, _offsetY);
        if (_frameWithTaskbar is not null) return _frameWithTaskbar;

        var shot = EnsureTaskbarShot(display);
        if (shot is null) return _framePlain ??= BuildFrame(display, null, _offsetX, _offsetY);

        _frameWithTaskbar = BuildFrame(display, (shot, _taskbarRectDip), _offsetX, _offsetY);
        return _frameWithTaskbar;
    }

    /// <summary>
    /// v1.11.0：一次性壁纸放置校准。
    ///
    /// 用 Progman 的 PrintWindow 抓“真实桌面”（只含壁纸与桌面图标，不含其它窗口），
    /// 与“自己按 UniformToFill 合成的预测帧”做配准，求出平移到正确位置的偏移量。
    /// 失败时保持 (0,0)，与旧行为一致。
    /// </summary>
    private static void EnsureCalibration(DisplayGeometry display)
    {
        if (_calibrationTried) return;
        // 失败（多半是桌面被窗口占满）后按间隔重试：用户关掉窗口、再拖一下卡片即可恢复。
        if (DateTime.UtcNow - _lastCalibrationUtc < CalibrationRetryInterval) return;
        _lastCalibrationUtc = DateTime.UtcNow;
        if (_wallpaper is null) return;

        try
        {
            var probe = BuildFrame(display, null, 0, 0);
            var actual = TryCaptureDesktop(display, out int capturedWidth, out int capturedHeight);
            if (actual is null) return;

            int maxShiftX = Math.Max(24, probe.Width / 6);
            int maxShiftY = Math.Max(24, probe.Height / 6);

            // 把卡片矩形从 DIP 换算到 probe（work）像素，供配准时排除。
            List<Rect>? excluded = null;
            var cards = CardsProvider?.Invoke();
            if (cards is { Count: > 0 })
            {
                excluded = new List<Rect>(cards.Count);
                foreach (var card in cards)
                {
                    if (card.IsEmpty) continue;
                    double x = (card.Left - probe.Bounds.Left) / probe.Bounds.Width * probe.Width;
                    double y = (card.Top - probe.Bounds.Top) / probe.Bounds.Height * probe.Height;
                    double w = card.Width / probe.Bounds.Width * probe.Width;
                    double h = card.Height / probe.Bounds.Height * probe.Height;
                    if (w > 1 && h > 1) excluded.Add(new Rect(x, y, w, h));
                }
            }

            var (dx, dy) = WallpaperAlignment.Estimate(
                probe.Pixels, probe.Width, probe.Height,
                actual, capturedWidth, capturedHeight,
                maxShiftX, maxShiftY, excluded);

            var dip = WallpaperAlignment.ToDip(dx, dy, probe.Bounds, probe.Width, probe.Height);
            _offsetX = dip.X;
            _offsetY = dip.Y;
            bool reliable = Math.Abs(dip.X) > 0.5 || Math.Abs(dip.Y) > 0.5;
            // 只有拿到非零偏移才算“校准完成”。返回 0 可能是“本来就对齐”，
            // 也可能是“这次被窗口干扰”，按间隔继续重试即可，代价很低。
            _calibrationTried = reliable;
            if (reliable)
            {
                // 校准改变了合成位置：清掉已生成的帧与按半径缓存的模糊图，下次重新合成。
                _framePlain = null;
                _frameWithTaskbar = null;
                LogService.Info($"壁纸校准：probe={probe.Width}×{probe.Height}, actual={capturedWidth}×{capturedHeight}, " +
                                $"像素偏移=({dx},{dy}), DIP=({dip.X:0.#},{dip.Y:0.#})");
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"壁纸校准失败：{ex.GetType().Name}");
        }
    }

    /// <summary>
    /// v1.11.0：抓“真实桌面”的像素（Progman 的 PrintWindow：壁纸 + 桌面图标，不含其它窗口），
    /// 作为校准基准。先打印到 Progman 全尺寸位图，再用 BitBlt 裁出本显示器那一块——
    /// 这样多显示器时也能取到正确区域。
    /// </summary>
    private static byte[]? TryCaptureDesktop(DisplayGeometry display, out int width, out int height)
    {
        width = 0;
        height = 0;
        IntPtr screenDc = IntPtr.Zero, fullDc = IntPtr.Zero, fullBmp = IntPtr.Zero, fullPrev = IntPtr.Zero;
        IntPtr outDc = IntPtr.Zero, outBmp = IntPtr.Zero, outPrev = IntPtr.Zero;
        try
        {
            var progman = NativeMethods.FindWindow("Progman", null);
            if (progman == IntPtr.Zero)
            {
                LogService.Warn("壁纸校准：找不到 Progman。");
                return null;
            }
            if (!NativeMethods.GetWindowRect(progman, out var windowRect) ||
                windowRect.Width < 64 || windowRect.Height < 64) return null;

            double scale = display.DpiScale > 0 ? display.DpiScale : 1;
            width = (int)Math.Round(display.BoundsDip.Width * scale);
            height = (int)Math.Round(display.BoundsDip.Height * scale);
            int offsetX = (int)Math.Round(display.BoundsDip.X * scale) - windowRect.Left;
            int offsetY = (int)Math.Round(display.BoundsDip.Y * scale) - windowRect.Top;
            if (width < 64 || height < 64 || offsetX < 0 || offsetY < 0) return null;
            if (offsetX + width > windowRect.Width || offsetY + height > windowRect.Height) return null;

            screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return null;

            fullDc = NativeMethods.CreateCompatibleDC(screenDc);
            fullBmp = NativeMethods.CreateCompatibleBitmap(screenDc, windowRect.Width, windowRect.Height);
            if (fullDc == IntPtr.Zero || fullBmp == IntPtr.Zero) return null;
            fullPrev = NativeMethods.SelectObject(fullDc, fullBmp);

            // 桌面窗口上 PrintWindow 有时返回 false 但内容已经画进 DC（实测 Win11 + DWM），
            // 因此这里不拿返回值当判据，改看最终像素是否有效。
            bool printed = NativeMethods.PrintWindow(progman, fullDc, NativeMethods.PW_RENDERFULLCONTENT);

            outDc = NativeMethods.CreateCompatibleDC(screenDc);
            outBmp = NativeMethods.CreateCompatibleBitmap(screenDc, width, height);
            if (outDc == IntPtr.Zero || outBmp == IntPtr.Zero) return null;
            outPrev = NativeMethods.SelectObject(outDc, outBmp);

            if (!NativeMethods.BitBlt(outDc, 0, 0, width, height, fullDc, offsetX, offsetY, NativeMethods.SRCCOPY))
            {
                LogService.Warn("壁纸校准：BitBlt 裁剪失败。");
                return null;
            }

            var info = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };

            var buffer = new byte[width * height * 4];
            int lines = NativeMethods.GetDIBits(outDc, outBmp, 0, (uint)height, buffer,
                ref info, NativeMethods.DIB_RGB_COLORS);
            if (lines == 0 || LooksBlank(buffer))
            {
                // 回退：直接抓屏幕对应区域。会含桌面图标与其它窗口，但配准只取“平滑点”，
                // 且 Estimate 带“改善不显著就不动”的门槛，最坏也只是保持默认对齐。
                LogService.Warn($"壁纸校准：PrintWindow 结果无效（ret={printed}, lines={lines}, " +
                                $"progman=0x{progman:X}, rect={windowRect.Left},{windowRect.Top},{windowRect.Width}x{windowRect.Height}, " +
                                $"首个像素=B{buffer[0]},G{buffer[1]},R{buffer[2]}），改用屏幕抓取。");
                return ScreenCapture.CaptureBgra(
                    (int)Math.Round(display.BoundsDip.X * scale),
                    (int)Math.Round(display.BoundsDip.Y * scale),
                    width, height, out _);
            }
            return buffer;
        }
        catch (Exception ex)
        {
            LogService.Warn($"壁纸校准抓取异常：{ex.GetType().Name}");
            return null;
        }
        finally
        {
            if (outDc != IntPtr.Zero && outPrev != IntPtr.Zero) NativeMethods.SelectObject(outDc, outPrev);
            if (outBmp != IntPtr.Zero) NativeMethods.DeleteObject(outBmp);
            if (outDc != IntPtr.Zero) NativeMethods.DeleteDC(outDc);
            if (fullDc != IntPtr.Zero && fullPrev != IntPtr.Zero) NativeMethods.SelectObject(fullDc, fullPrev);
            if (fullBmp != IntPtr.Zero) NativeMethods.DeleteObject(fullBmp);
            if (fullDc != IntPtr.Zero) NativeMethods.DeleteDC(fullDc);
            if (screenDc != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>抓取结果是否几乎全黑（PrintWindow 没画上内容的典型表现）。</summary>
    private static bool LooksBlank(byte[] pixels)
    {
        if (pixels.Length < 16) return true;
        int step = Math.Max(4, (pixels.Length / 4096) / 4 * 4);
        int samples = 0, dark = 0;
        for (int i = 0; i + 3 < pixels.Length; i += step)
        {
            samples++;
            if (pixels[i] < 10 && pixels[i + 1] < 10 && pixels[i + 2] < 10) dark++;
        }
        return samples > 0 && dark >= samples * 0.95;
    }

    /// <summary>
    /// 把整屏画面画进一张位图：壁纸铺满 + 任务栏（可选）叠在其真实位置。
    /// 绘制坐标用 DIP 的“屏幕内相对坐标”，最后整体缩放到合成分辨率。
    /// </summary>
    private static Frame BuildFrame(DisplayGeometry display, (BitmapSource Shot, Rect Rect)? taskbar,
        double offsetX, double offsetY, bool sharp = false)
    {
        var bounds = display.BoundsDip;
        var work = WorkSize(bounds, display.DpiScale, sharp);
        double scale = work.Width / bounds.Width;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(scale, scale));

            if (_wallpaper is { PixelWidth: > 0, PixelHeight: > 0 } wallpaper)
            {
                // UniformToFill：按整屏比例放大到刚好铺满，多出来的部分居中裁掉。
                double fill = Math.Max(bounds.Width / wallpaper.PixelWidth, bounds.Height / wallpaper.PixelHeight);
                double width = wallpaper.PixelWidth * fill;
                double height = wallpaper.PixelHeight * fill;
                // v1.11.0：加上校准偏移，复刻系统实际的放置（见 EnsureCalibration）。
                dc.DrawImage(wallpaper, new Rect(
                    (bounds.Width - width) / 2 + offsetX,
                    (bounds.Height - height) / 2 + offsetY,
                    width, height));
            }
            else
            {
                var accent = Application.Current?.TryFindResource("AccentBrush") as SolidColorBrush;
                dc.DrawRectangle(CreateFallbackBrush(accent?.Color ?? Color.FromRgb(0x4C, 0xC2, 0xFF)),
                    null, new Rect(0, 0, bounds.Width, bounds.Height));
            }

            if (taskbar is { } bar && bar.Rect.Width > 1 && bar.Rect.Height > 1)
                dc.DrawImage(bar.Shot, bar.Rect);

            dc.Pop();
        }

        var target = new RenderTargetBitmap(work.Width, work.Height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);

        int stride = work.Width * 4;
        var pixels = new byte[stride * work.Height];
        target.CopyPixels(pixels, stride, 0);

        return new Frame { Pixels = pixels, Width = work.Width, Height = work.Height, Bounds = bounds };
    }

    /// <summary>把合成帧模糊成最终位图。整屏只有这一次模糊，因此画面上不存在分界。</summary>
    private static BitmapSource Render(Frame frame, double blurRadiusDip)
    {
        var pixels = (byte[])frame.Pixels.Clone();

        if (double.IsFinite(blurRadiusDip) && blurRadiusDip > 0.2)
        {
            // 模糊半径按“合成宽 / 屏幕 DIP 宽”换算，屏幕上的视觉强度才与滑块数值一致。
            double pxPerDip = frame.Width / Math.Max(1, frame.Bounds.Width);
            GaussianBlur.Apply(pixels, frame.Width, frame.Height, blurRadiusDip * pxPerDip);
        }

        // DPI 按合成宽与屏幕 DIP 宽的比例给，Image 铺满整屏时正好 1:1，不会二次缩放。
        double dpiX = 96 * frame.Width / Math.Max(1, frame.Bounds.Width);
        double dpiY = 96 * frame.Height / Math.Max(1, frame.Bounds.Height);
        var bitmap = BitmapSource.Create(frame.Width, frame.Height, dpiX, dpiY,
            PixelFormats.Bgra32, null, pixels, frame.Width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    // ---------------------------------------------------------------------
    // 任务栏截图
    // ---------------------------------------------------------------------

    /// <summary>
    /// 抓任务栏（只抓一次）。必须在窗口 Show 之前调用——视图一旦盖住任务栏，抓到的就是自己的像素。
    /// </summary>
    private static BitmapSource? EnsureTaskbarShot(DisplayGeometry display)
    {
        if (_taskbarShot is not null) return _taskbarShot;
        if (_taskbarTried) return null;
        _taskbarTried = true;

        try
        {
            var rect = DisplayGeometry.TaskbarRectPhysical();
            if (rect is null) return null;

            var dip = TaskbarRectDip(rect.Value, display.BoundsDip, display.DpiScale);
            if (dip.Width < 16 || dip.Height < 16) return null;

            var shot = ScreenCapture.Capture(rect.Value.Left, rect.Value.Top, rect.Value.Width, rect.Value.Height);
            if (shot is null) return null;

            _taskbarShot = shot;
            _taskbarRectDip = dip;
            return shot;
        }
        catch (Exception ex)
        {
            LogService.Warn($"任务栏截图失败：{ex.GetType().Name}");
            return null;
        }
    }

    /// <summary>
    /// 任务栏物理矩形 → 相对整屏左上角的 DIP 矩形。
    /// 只取与本屏相交的部分，并校验它确实贴着屏幕某条边（任务栏是停靠的）：
    /// 多显示器混合缩放时，另一块屏的任务栏会被判为无效，宁可不叠也不错位。
    /// </summary>
    public static Rect TaskbarRectDip(NativeMethods.RECT rect, Rect bounds, double dpiScale)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || rect.Width <= 0 || rect.Height <= 0) return Rect.Empty;

        double scale = double.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1;
        var mapped = new Rect(
            rect.Left / scale - bounds.Left,
            rect.Top / scale - bounds.Top,
            rect.Width / scale,
            rect.Height / scale);

        mapped.Intersect(new Rect(0, 0, bounds.Width, bounds.Height));
        if (mapped.IsEmpty || mapped.Width < 16 || mapped.Height < 16) return Rect.Empty;

        // 任务栏必然贴着屏幕的一条边；不贴边说明换算出来的坐标是错的。
        const double tolerance = 2;
        bool docked = mapped.Top <= tolerance || mapped.Bottom >= bounds.Height - tolerance
                      || mapped.Left <= tolerance || mapped.Right >= bounds.Width - tolerance;
        return docked ? mapped : Rect.Empty;
    }

    /// <summary>
    /// 合成分辨率（像素）。默认按整屏物理宽的一半取，夹在 480–1280 之间；
    /// <paramref name="sharp"/>=true 时（模糊关闭）按整屏物理宽 1:1 取，上限 4096，
    /// 保证交给 Image 的位图与屏幕像素一一对应，不会出现“没模糊却发虚”。
    /// </summary>
    public static (int Width, int Height) WorkSize(Rect boundsDip, double dpiScale, bool sharp = false)
    {
        double screenWidth = Math.Max(320, boundsDip.Width);
        double scale = double.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1;
        double physical = screenWidth * scale;
        int width = sharp
            ? (int)Math.Clamp(Math.Round(physical), MinWorkWidth, MaxSharpWidth)
            : (int)Math.Clamp(Math.Round(physical * 0.5), MinWorkWidth, MaxWorkWidth);

        double aspect = boundsDip.Width > 0 ? boundsDip.Height / boundsDip.Width : 9.0 / 16.0;
        int height = Math.Max(1, (int)Math.Round(width * Math.Max(0.2, aspect)));
        return (width, height);
    }

    // ---------------------------------------------------------------------
    // 壁纸
    // ---------------------------------------------------------------------

    /// <summary>
    /// 解码当前桌面壁纸（只解一次，宽度与合成分辨率同量级）。
    /// 取不到壁纸（纯色桌面、权限受限）时返回 null，由调用方退回强调色渐变。
    /// </summary>
    private static BitmapSource? EnsureWallpaper(DisplayGeometry display)
    {
        if (_wallpaper is not null) return _wallpaper;
        _wallpaperTried = true;

        var path = GetWallpaperPath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

        try
        {
            var work = WorkSize(display.BoundsDip, display.DpiScale);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = work.Width;
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            _wallpaper = image;
            return image;
        }
        catch (Exception ex)
        {
            LogService.Warn($"解码壁纸失败：{ex.GetType().Name}");
            return null;
        }
    }

    private static string? GetWallpaperPath()
    {
        var buffer = new System.Text.StringBuilder(MaxPath);
        if (SystemParametersInfo(SPI_GETDESKWALLPAPER, buffer.Capacity, buffer, 0) && buffer.Length > 0)
            return buffer.ToString();
        return null;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode,
        SetLastError = true)]
    private static extern bool SystemParametersInfo(int action, int param, System.Text.StringBuilder buffer, int winIni);

    /// <summary>没有壁纸时的兜底底色：由强调色压暗得到的深色渐变。</summary>
    public static Brush CreateFallbackBrush(Color accent)
    {
        double r = accent.R / 255.0, g = accent.G / 255.0, b = accent.B / 255.0;
        // 混入 78% 的黑，得到足够暗、能压住白色标题与图标的底色。
        Color top = Color.FromRgb((byte)(r * 56), (byte)(g * 56), (byte)(b * 56));
        Color bottom = Color.FromRgb((byte)(r * 22 + 8), (byte)(g * 22 + 8), (byte)(b * 22 + 10));
        var brush = new LinearGradientBrush(top, bottom, 90);
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }
}
