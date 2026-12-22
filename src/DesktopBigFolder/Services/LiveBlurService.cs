// 文件：src\DesktopBigFolder\Services\LiveBlurService.cs
// 说明：v1.18.0 实时动态背景模糊的抓帧管线。
//
//       与 GlassBackdropService（静态模糊）的分工：
//         静态模糊 = 解码壁纸文件 → 缩到 1/8 → 两次高斯 → 一张共享瓦片，只有换壁纸才重建；
//         实时模糊 = 后台线程持续抓「屏幕合成画面」→ 按卡片矩形裁剪 → 高斯 → 逐帧下发。
//       两者互斥：同一时刻只有一种形态在生效（由 CardStyle 决定）。
//
// 为什么抓「屏幕合成画面」而不是壁纸文件：
//   用户要的是“卡片背后真实的样子”——动态壁纸（Wallpaper Engine 等）、桌面图标、
//   甚至铺满桌面的视频窗口，都只存在于合成后的屏幕画面里，壁纸文件里没有。
//
// 为什么必须配 SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)：
//   抓屏一定会抓到卡片自己上一帧画出来的模糊底，形成“模糊套模糊”的反馈闭环。
//   项目实测（v1.18.0 开发期）：开启排除时两张相隔 2 秒的帧平均像素差 9.25
//   （背景在动），关闭时只有 0.063（背景被冻结成一块死色）。因此排除不是优化项，
//   而是正确性的前提。
//
// 为什么用 GDI BitBlt 而不是 DXGI Desktop Duplication：
//   ① 只需要卡片那一小块（约 350×350），BitBlt 的代价与面积成正比，比 DXGI 复制
//      整屏（3440×1440 ≈ 500 万像素）便宜一个数量级；
//   ② 项目已有经过验证的 GDI 抓屏路径（ScreenCapture / 壁纸校准），零新增原生依赖；
//   ③ DXGI 需要引入 IDXGIOutputDuplication 等一整套 COM 互操作，收益只有在
//      “需要 60fps 全屏”时才体现，本场景用不上。
//   若将来要支持全屏实时模糊，只需替换本类的 Capture 实现，其余接口不变。

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Models;
using DesktopBigFolder.Native;

namespace DesktopBigFolder.Services;

/// <summary>
/// 实时模糊抓帧服务。所有开销都在后台线程，UI 线程只负责把算好的位图贴到卡片上。
/// </summary>
internal sealed class LiveBlurService : IDisposable
{
    /// <summary>
    /// 一张需要用实时模糊渲染的卡片。
    /// 坐标为**物理像素**的卡片矩形；<paramref name="BlurPx"/> 是同单位的模糊半径。
    /// </summary>
    internal readonly record struct Target(string Key, int X, int Y, int Width, int Height, int BlurPx);

    /// <summary>降采样倍数：抓到的画面先缩小再模糊，成本降到 1/4，视觉上看不出差别。</summary>
    private const int Downscale = 2;

    /// <summary>每张卡的抓取表面（GDI 对象 + 复用缓冲）。全部在后台线程创建与释放。</summary>
    private sealed class Surface : IDisposable
    {
        public int Width;
        public int Height;
        public IntPtr Dc = IntPtr.Zero;
        public IntPtr Bitmap = IntPtr.Zero;
        public IntPtr OldBitmap = IntPtr.Zero;
        public byte[] Pixels = Array.Empty<byte>();
        public byte[] Small = Array.Empty<byte>();
        public byte[] Scratch = Array.Empty<byte>();
        public byte[] Output = Array.Empty<byte>();
        public int SmallWidth;
        public int SmallHeight;

        public void Dispose()
        {
            if (Dc != IntPtr.Zero && OldBitmap != IntPtr.Zero)
            {
                NativeMethods.SelectObject(Dc, OldBitmap);
                OldBitmap = IntPtr.Zero;
            }
            if (Bitmap != IntPtr.Zero)
            {
                NativeMethods.DeleteObject(Bitmap);
                Bitmap = IntPtr.Zero;
            }
            if (Dc != IntPtr.Zero)
            {
                NativeMethods.DeleteDC(Dc);
                Dc = IntPtr.Zero;
            }
            Pixels = Array.Empty<byte>();
            Small = Array.Empty<byte>();
            Scratch = Array.Empty<byte>();
            Output = Array.Empty<byte>();
            Width = 0;
            Height = 0;
        }
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Surface> _surfaces = new();
    private Target[] _targets = Array.Empty<Target>();
    private Thread? _worker;
    private volatile bool _running;
    private SynchronizationContext? _ui;
    private int _fps = AppearanceLimits.DefaultLiveBlurFps;
    private int _consecutiveFailures;

    /// <summary>一帧就绪。<c>Key</c> 为卡片标识，<c>Frame</c> 为 null 表示这一帧抓取失败。回调在 UI 线程。</summary>
    public event Action<string, BitmapSource?>? FrameReady;

    public bool IsRunning => _running;

    /// <summary>启动后台抓帧线程。重复调用无副作用。</summary>
    public void Start()
    {
        if (_running) return;
        _ui = SynchronizationContext.Current;
        _running = true;
        _consecutiveFailures = 0;
        _worker = new Thread(Loop)
        {
            IsBackground = true,
            Name = "LiveBlurCapture",
            // 略低于普通线程：模糊跟不上不会影响交互，界面响应优先。
            Priority = ThreadPriority.BelowNormal
        };
        _worker.Start();
        LogService.Info($"实时模糊已启动（目标 {_fps}fps，降采样 1/{Downscale}）。");
    }

    /// <summary>停止后台线程并释放全部 GDI 资源。阻塞等待线程退出（通常 < 100ms）。</summary>
    public void Stop()
    {
        if (!_running) return;
        _running = false;
        var worker = _worker;
        _worker = null;
        try
        {
            // 线程循环里每帧都会让出至少 1ms，正常情况下立刻就能看到 _running=false。
            // 给足 2 秒是防御性的：若它恰好卡在一次 BitBlt 里，宁可多等一会儿，
            // 也不能在线程还活着的时候释放它正在用的 GDI 表面（那是释放后使用）。
            worker?.Join(2000);
            if (worker is { IsAlive: true })
            {
                LogService.Warn("实时模糊线程未在 2 秒内退出，本次跳过资源回收（下次启动会复用表面）。");
                return;
            }
        }
        catch { }

        lock (_gate)
        {
            foreach (var surface in _surfaces.Values) surface.Dispose();
            _surfaces.Clear();
            _targets = Array.Empty<Target>();
        }
        LogService.Info("实时模糊已停止。");
    }

    /// <summary>更新需要渲染的卡片集合。UI 线程调用；只替换引用，不碰后台线程正在用的 GDI 对象。</summary>
    public void SetTargets(IReadOnlyList<Target> targets)
    {
        var copy = new Target[targets.Count];
        for (int i = 0; i < targets.Count; i++) copy[i] = targets[i];
        Volatile.Write(ref _targets, copy);
    }

    /// <summary>
    /// 回收已不在目标表里的 GDI 表面。
    ///
    /// 必须由**后台线程**在每帧开头调用：GDI 表面在 Created 与 Deleted 上都不跨线程安全，
    /// 如果让 UI 线程在 SetTargets 里顺手删除，可能正好删掉后台线程正在 BitBlt 的那块，
    /// 属于“释放后使用”。把生命周期收拢到一个线程上，代价只是每帧建一个 ≤9 项的小集合。
    /// </summary>
    private void PruneSurfaces(Target[] targets)
    {
        lock (_gate)
        {
            if (_surfaces.Count == 0) return;

            // v1.18.1：这里原来有一条「_surfaces.Count <= targets.Length 就返回」的快速路径，
            // 但比较的是数量而不是 key：卡片增删后数量恰好相等时，已失效的表面不会被回收
            // （表现为 GDI 对象随使用时间缓慢增长）。目标表只有个位数，每帧建一个 HashSet
            // 的代价可以忽略，因此直接按 key 判定。
            var alive = new HashSet<string>(StringComparer.Ordinal);
            foreach (var target in targets) alive.Add(target.Key);

            List<string>? dead = null;
            foreach (var key in _surfaces.Keys)
            {
                if (alive.Contains(key)) continue;
                (dead ??= new List<string>()).Add(key);
            }
            if (dead is null) return;
            foreach (var key in dead)
            {
                _surfaces[key].Dispose();
                _surfaces.Remove(key);
            }
        }
    }

    /// <summary>调整帧率（10–60）。模糊后的画面看不出高帧率差异，默认 24 足够。</summary>
    public void SetFps(int fps)
    {
        int clamped = AppearanceLimits.ClampLiveBlurFps(fps);
        if (_fps == clamped) return;
        _fps = clamped;
        LogService.Info($"实时模糊帧率：{_fps}fps");
    }

    // ---------------------------------------------------------------------
    // 后台循环
    // ---------------------------------------------------------------------

    private void Loop()
    {
        while (_running)
        {
            var clock = Stopwatch.StartNew();
            var targets = Volatile.Read(ref _targets);

            // v1.18.1：虚拟桌面尺寸每帧重读一次，而不是线程启动时读一次。
            // 切分辨率 / 插拔投影仪后桌面矩形会变，沿用旧值会让整批卡片的
            // 抓取矩形全部落在“旧桌面”之外，表现为所有卡片同时失效。
            int virtualX = NativeMethods.GetSystemMetrics(76);
            int virtualY = NativeMethods.GetSystemMetrics(77);
            int virtualW = NativeMethods.GetSystemMetrics(78);
            int virtualH = NativeMethods.GetSystemMetrics(79);
            if (virtualW <= 0 || virtualH <= 0)
            {
                virtualX = 0;
                virtualY = 0;
                virtualW = Math.Max(1, NativeMethods.GetSystemMetrics(0));
                virtualH = Math.Max(1, NativeMethods.GetSystemMetrics(1));
            }

            // 先回收不再需要的表面（例如卡片被删除、或用户切换了形式）。
            PruneSurfaces(targets);

            if (targets.Length > 0)
            {
                IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
                if (screenDc == IntPtr.Zero)
                {
                    // 桌面切换 / 会话锁定瞬间拿不到屏幕 DC：歇一会儿再试，不要把失败帧刷给卡片。
                    Thread.Sleep(200);
                    continue;
                }
                try
                {
                    foreach (var target in targets)
                    {
                        if (!_running) break;
                        BitmapSource? frame = null;
                        try
                        {
                            frame = Capture(target, screenDc, virtualX, virtualY, virtualW, virtualH);
                        }
                        catch (Exception ex)
                        {
                            if (_consecutiveFailures++ < 3)
                                LogService.Warn($"实时模糊抓帧失败：{ex.GetType().Name}");
                        }
                        if (frame is not null) _consecutiveFailures = 0;
                        Post(target.Key, frame);
                    }
                }
                finally
                {
                    NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
                }
            }

            double interval = 1000.0 / Math.Max(AppearanceLimits.MinLiveBlurFps, _fps);
            double wait = interval - clock.Elapsed.TotalMilliseconds;
            // 一帧已经超时（卡片太多或机器较慢）时不要空转，让出 CPU 给别的线程。
            Thread.Sleep(wait >= 1 ? (int)wait : 1);
        }
    }

    private void Post(string key, BitmapSource? frame)
    {
        var ui = _ui;
        if (ui is null) return;
        ui.Post(_ =>
        {
            if (_running) FrameReady?.Invoke(key, frame);
        }, null);
    }

    // ---------------------------------------------------------------------
    // 抓取 + 模糊
    // ---------------------------------------------------------------------

    private BitmapSource? Capture(Target target, IntPtr screenDc,
        int virtualX, int virtualY, int virtualW, int virtualH)
    {
        if (target.Width < 8 || target.Height < 8) return null;

        // 外扩一圈再抓：高斯在边缘会做采样钳制，只抓卡片本身会让边缘像素
        // 反复采样自身，表现为卡片四周一圈“拖尾”。多抓 pad 像素，模糊完只取中间。
        int pad = Math.Max(4, target.BlurPx * 2);

        int screenLeft = virtualX;
        int screenTop = virtualY;
        int screenRight = virtualX + virtualW;
        int screenBottom = virtualY + virtualH;

        // v1.18.1：外扩矩形越界时**裁剪**而不是放弃整帧。
        // 旧实现只要外扩后超出虚拟桌面就 return null，于是贴着屏幕上/左/右边缘的
        // 卡片永远拿不到帧（实测 3440×1440 上有 4 张卡片因此一直退回静态壁纸底）。
        // 贴边时唯一损失的是那一侧没有外扩采样，模糊在紧贴屏幕边缘处略“硬”，
        // 而屏幕外本来也没有内容，视觉上不可见。
        int captureX = Math.Max(target.X - pad, screenLeft);
        int captureY = Math.Max(target.Y - pad, screenTop);
        int captureRight = Math.Min(target.X + target.Width + pad, screenRight);
        int captureBottom = Math.Min(target.Y + target.Height + pad, screenBottom);

        int captureW = captureRight - captureX;
        int captureH = captureBottom - captureY;
        if (captureW < 8 || captureH < 8) return null;

        // 卡片本体与抓取矩形的交集。正常情况下就是卡片本身；卡片若有一半在屏幕外，
        // 交集会变小，此时输出位图跟着变小（卡片按 Stretch.Fill 铺满，不会错位）。
        int cardLeft = Math.Max(target.X, captureX);
        int cardTop = Math.Max(target.Y, captureY);
        int cardRight = Math.Min(target.X + target.Width, captureRight);
        int cardBottom = Math.Min(target.Y + target.Height, captureBottom);
        if (cardRight - cardLeft < 8 || cardBottom - cardTop < 8) return null;

        Surface surface;
        lock (_gate)
        {
            if (!_surfaces.TryGetValue(target.Key, out surface!))
            {
                surface = new Surface();
                _surfaces[target.Key] = surface;
            }
            if (!EnsureSurface(surface, captureW, captureH)) return null;
        }

        if (!NativeMethods.BitBlt(surface.Dc, 0, 0, captureW, captureH, screenDc,
                captureX, captureY, NativeMethods.SRCCOPY | NativeMethods.CAPTUREBLT))
        {
            return null;
        }

        var info = new NativeMethods.BITMAPINFO
        {
            bmiHeader = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = captureW,
                // 负高度 = 自上而下，与 WPF 的像素排布一致。
                biHeight = -captureH,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            }
        };
        if (NativeMethods.GetDIBits(surface.Dc, surface.Bitmap, 0, (uint)captureH,
                surface.Pixels, ref info, NativeMethods.DIB_RGB_COLORS) == 0)
        {
            return null;
        }

        int smallW = captureW / Downscale;
        int smallH = captureH / Downscale;
        DownscaleBox(surface.Pixels, captureW, captureH, surface.Small, smallW, smallH);

        // 半径同步按降采样比例折算：屏幕上的视觉强度才与滑块数值一致。
        double radius = target.BlurPx / (double)Downscale;
        GaussianBlur.Apply(surface.Small, smallW, smallH, radius, surface.Scratch);

        // 只取卡片本体那块，把外扩的边角丢掉。
        // v1.18.1：按「卡片相对抓取矩形的实际偏移」计算，而不是用 pad 的占比反推。
        // 外扩矩形被屏幕边缘裁掉后两侧不再对称，比例算法会把卡片本体取偏，
        // 表现为卡片里的画面整体错开一段——贴边卡片尤其明显。
        int innerX = (cardLeft - captureX) / Downscale;
        int innerY = (cardTop - captureY) / Downscale;
        int innerW = (cardRight - cardLeft) / Downscale;
        int innerH = (cardBottom - cardTop) / Downscale;
        if (innerW < 4 || innerH < 4) return null;
        if (innerX + innerW > smallW) innerW = smallW - innerX;
        if (innerY + innerH > smallH) innerH = smallH - innerY;
        if (innerW < 4 || innerH < 4) return null;

        int outStride = innerW * 4;
        int needed = outStride * innerH;
        if (surface.Output.Length != needed) surface.Output = new byte[needed];

        for (int y = 0; y < innerH; y++)
        {
            int src = ((innerY + y) * smallW + innerX) * 4;
            Buffer.BlockCopy(surface.Small, src, surface.Output, y * outStride, outStride);
        }

        // Bgr32：GDI 抓来的 alpha 位恒为 0，若用 Bgra32 整张图会变成全透明。
        var bitmap = BitmapSource.Create(innerW, innerH, 96, 96,
            PixelFormats.Bgr32, null, surface.Output, outStride);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>按需创建/复用 GDI 表面与缓冲；尺寸变化时整组重建。</summary>
    private static bool EnsureSurface(Surface surface, int width, int height)
    {
        if (surface.Width == width && surface.Height == height && surface.Dc != IntPtr.Zero)
            return true;

        surface.Dispose();
        try
        {
            IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return false;
            try
            {
                surface.Dc = NativeMethods.CreateCompatibleDC(screenDc);
                surface.Bitmap = NativeMethods.CreateCompatibleBitmap(screenDc, width, height);
                if (surface.Dc == IntPtr.Zero || surface.Bitmap == IntPtr.Zero) return false;
                surface.OldBitmap = NativeMethods.SelectObject(surface.Dc, surface.Bitmap);
            }
            finally
            {
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }

            surface.Width = width;
            surface.Height = height;
            surface.Pixels = new byte[width * height * 4];
            surface.SmallWidth = width / Downscale;
            surface.SmallHeight = height / Downscale;
            surface.Small = new byte[surface.SmallWidth * surface.SmallHeight * 4];
            surface.Scratch = new byte[surface.Small.Length];
            return true;
        }
        catch (Exception ex)
        {
            LogService.Warn($"实时模糊 GDI 表面创建失败：{ex.GetType().Name}");
            surface.Dispose();
            return false;
        }
    }

    /// <summary>
    /// 2×2 盒式降采样。用区域平均而不是隔点取样：隔点会把壁纸的细密纹理采成噪点，
    /// 模糊之后表现为一层抖动。
    /// </summary>
    private static void DownscaleBox(byte[] src, int srcW, int srcH, byte[] dst, int dstW, int dstH)
    {
        if (dst.Length < dstW * dstH * 4) return;
        for (int y = 0; y < dstH; y++)
        {
            int sy0 = y * Downscale;
            int sy1 = Math.Min(srcH - 1, sy0 + 1);
            int row0 = sy0 * srcW * 4;
            int row1 = sy1 * srcW * 4;
            int dstRow = y * dstW * 4;
            for (int x = 0; x < dstW; x++)
            {
                int sx0 = x * Downscale * 4;
                int sx1 = Math.Min(srcW - 1, x * Downscale + 1) * 4;
                int d = dstRow + x * 4;
                for (int c = 0; c < 3; c++)
                {
                    int sum = src[row0 + sx0 + c] + src[row0 + sx1 + c]
                              + src[row1 + sx0 + c] + src[row1 + sx1 + c];
                    dst[d + c] = (byte)((sum + 2) >> 2);
                }
                dst[d + 3] = 255;
            }
        }
    }

    public void Dispose() => Stop();
}
