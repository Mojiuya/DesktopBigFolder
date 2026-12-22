// 文件：src\DesktopBigFolder\Views\BigFolderWindow.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopBigFolder.Models;
using DesktopBigFolder.Native;
using DesktopBigFolder.Services;

namespace DesktopBigFolder.Views;

/// <summary>
/// 把 BigFolderCard 承载为一个独立的无边框工具窗口，放在桌面层上方。
///
/// 为什么不再 SetParent 到 Explorer：
///  - 跨进程 SetParent 在受限令牌/沙箱下会被拒绝（Win32 5），也让 Explorer 子链表承担风险；
///  - 本实现完全不侵入 Explorer、不创建 Explorer 子窗口、不注入；
///  - 窗口只在卡片矩形内拦截鼠标，空白桌面点击仍到 Explorer，B4 由低频点击监听处理；
///  - 失去激活时调用 SetWindowPos(HWND_BOTTOM)，保持“在桌面之上、普通应用之下”的层级。
/// 取舍：Win+D 显示桌面时普通顶层工具窗口可能被一起最小化；这是不侵入 Explorer 的代价，
/// 已在 README 已知限制中记录。
/// </summary>
internal sealed class BigFolderWindow : IDisposable
{
    private readonly BigFolderModel _folder;
    private readonly HwndSource _source;
    private readonly BigFolderCard _card;
    private readonly Rect _workArea;
    private CardDropTarget? _dropTarget;
    private CardShadowWindow? _shadow;
    private bool _shadowEnabled;
    private bool _boundsPending;
    private bool _visible = true;
    private bool _disposed;

    /// <summary>v1.18.0：抓屏排除状态。阴影窗口可能后建，建好时要补上同样的设置。</summary>
    private bool _captureExcluded;

    /// <summary>下一次 ApplyBounds 是否要打一条定位日志（创建后打一次，避免拖动时刷屏）。</summary>
    private bool _boundsLogPending = true;


    /// <summary>
    /// 拖动改行列期间的临时度量与逻辑坐标。
    /// 非 null 时 <see cref="ApplyBounds"/> 优先用它——卡片已经按新尺寸重排，
    /// 窗口必须同步放大，否则卡片会超出客户区被裁掉。
    /// </summary>
    private CardMetrics? _previewMetrics;
    private double _previewX;
    private double _previewY;

    public BigFolderWindow(BigFolderModel folder, ShellIconService icons, Rect workArea,
        Func<Rect, bool, SnapResult>? snapProvider = null,
        Action<double?, double?>? guidesChanged = null,
        bool shadowEnabled = true,
        CardPalette? palette = null)
    {
        _folder = folder;
        _workArea = workArea;
        var metrics = CardMetrics.Calculate(folder.Rows, folder.Columns, workArea, folder.ShowName,
            folder.NameFontSize);
        var initialScale = GetSystemScale();
        (int X, int Y) position = ((int)Math.Round(folder.X * initialScale), (int)Math.Round(folder.Y * initialScale));

        var parameters = new HwndSourceParameters("DesktopBigFolder.Card." + folder.Id)
        {
            WindowStyle = unchecked((int)0x80000000) | NativeMethods.WS_VISIBLE | NativeMethods.WS_CLIPSIBLINGS, // WS_POPUP
            ExtendedWindowStyle = NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_LAYERED,
            PositionX = position.X,
            PositionY = position.Y,
            Width = Math.Max(1, (int)Math.Round(metrics.WindowWidth * initialScale)),
            Height = Math.Max(1, (int)Math.Round(metrics.WindowHeight * initialScale)),
            UsesPerPixelOpacity = true
        };

        _source = new HwndSource(parameters);
        _source.CompositionTarget.BackgroundColor = Colors.Transparent;
        _source.AddHook(WndProc);
        _card = new BigFolderCard();
        _card.Initialize(folder, icons, workArea);
        // 修复 1：创建窗口时就把当前主题调色板下发一次，卡片不必等到下次切换才正确。
        if (palette is not null) _card.ApplyTheme(palette);
        _source.RootVisual = _card;
        NativeMethods.TrySetDesktopOwner(_source.Handle);
        _card.ItemActivated += (f, i) => ItemActivated?.Invoke(this, f, i);
        _card.ItemContextMenuRequested += (f, i, p) => ItemContextMenuRequested?.Invoke(this, f, i, p);
        _card.ExpandRequested += f => ExpandRequested?.Invoke(this, f);
        _card.CardContextMenuRequested += f => CardContextMenuRequested?.Invoke(this, f);
        _card.SelectionChanged += f => SelectionChanged?.Invoke(this, f);
        _card.FolderChanged += f => FolderChanged?.Invoke(this, f);
        _card.ResizeCommitted += (f, r, c, x, y) => ResizeCommitted?.Invoke(this, f, r, c, x, y);
        _card.FilesDropped += files => FilesDropped?.Invoke(this, files);
        _card.MoveCommitted += (f, x, y) => MoveCommitted?.Invoke(this, f, x, y);
        _card.DeleteRequested += f => DeleteRequested?.Invoke(this, f);
        _card.ItemDraggedOut += (f, i, p) => ItemDraggedOut?.Invoke(this, f, i, p);
        _card.ItemDragMoved += (f, i, p) => ItemDragMoved?.Invoke(this, f, i, p);
        _card.ItemDragCanceled += f => ItemDragCanceled?.Invoke(this, f);
        // 拖动改行列时卡片实时给出新度量与预览位置：窗口要跟着改大小，实现"边拖边重排"。
        _card.LayoutPreviewed += OnCardLayoutPreviewed;
        _card.LayoutPreviewEnded += OnCardLayoutPreviewEnded;
        _card.SnapProvider = snapProvider;
        if (guidesChanged is not null)
            _card.GuidesChanged += guidesChanged;

        // F3：在 HwndSource 上注册原生 IDropTarget。App 已在 UI 线程调用 OleInitialize。
        _dropTarget = new CardDropTarget(_source.Handle, _card.SetDragHighlight, _card.RaiseFilesDropped,
            () => _card.CanAcceptDrop);
        if (!_dropTarget.Register())
        {
            _dropTarget.Dispose();
            _dropTarget = null;
            // 原生注册失败时回退 WPF；XAML 默认关闭 AllowDrop，避免与原生目标抢注册。
            _card.AllowDrop = true;
        }

        _shadowEnabled = shadowEnabled;
        if (_shadowEnabled) _shadow = new CardShadowWindow();

        folder.PropertyChanged += OnFolderPropertyChanged;
        ApplyBounds();
        LogService.Info($"卡片窗口创建：{folder.Name} ({folder.Rows}×{folder.Columns}), hwnd=0x{_source.Handle:X}");
    }

    public BigFolderModel Folder => _folder;
    public BigFolderCard Card => _card;
    public IntPtr Handle => _disposed ? IntPtr.Zero : _source.Handle;

    /// <summary>v1.18.0：阴影窗口句柄；未创建阴影时为 <see cref="IntPtr.Zero"/>。</summary>
    public IntPtr ShadowHandle => _shadow?.Handle ?? IntPtr.Zero;

    /// <summary>v1.18.0：该卡片窗口当前的 DPI 缩放（DIP → 物理像素）。实时抓帧按它换算。</summary>
    public double DpiScale => GetScale();

    /// <summary>
    /// 卡片可见区域在屏幕上的矩形（DIP，96 DPI 逻辑坐标），不含阴影外扩与窗口留白。
    /// 展开面板用它算「卡片远离屏幕中心的那一角」，作为缩放定点；
    /// 拖动改行列的预览期间返回预览位置，保证动画起点与用户看到的卡片一致。
    /// </summary>
    public Rect GetCardBounds()
    {
        if (_disposed || _source.IsDisposed) return Rect.Empty;
        var metrics = _previewMetrics ?? _card.Metrics;
        double logicalX = _previewMetrics is null ? _folder.X : _previewX;
        double logicalY = _previewMetrics is null ? _folder.Y : _previewY;
        return new Rect(
            logicalX + CardMetrics.WindowMargin,
            logicalY + CardMetrics.WindowMargin,
            metrics.CardWidth,
            metrics.CardHeight);
    }

    /// <summary>托盘锁定开关；只改卡片行为，不重建窗口。</summary>
    public void SetLocked(bool locked) => _card.SetLocked(locked);

    /// <summary>v1.14.1：跨卡片拖动时，高亮“松手会落入”的这张卡片。</summary>
    public void SetDropTargetHighlight(bool on) => _card.SetDragHighlight(on);

    /// <summary>托盘图标名字开关；重建卡片内部网格。</summary>
    public void SetShowItemNames(bool visible) => _card.SetShowItemNames(visible);

    /// <summary>托盘文字背景透明度；只刷新名字胶囊，不重建卡片。</summary>
    public void SetNameBackgroundOpacity(double opacity) => _card.SetNameBackgroundOpacity(opacity);

    /// <summary>主题切换后显式刷新已存在卡片，避免只有新建卡片拿到新 Brush。</summary>
    public void RefreshTheme() => _card.RefreshTheme();

    /// <summary>v1.9.0：图标遮罩（全局设置，逐卡片下发）。</summary>
    public void SetIconMask(IconMask mask) => _card.SetIconMask(mask);

    /// <summary>修复 1：把最新调色板下发给这张卡片（已存在的卡片也会真正换色）。</summary>
    public void SetTheme(CardPalette palette) => _card.ApplyTheme(palette);

    /// <summary>v1.17.0：模糊数值变化时只刷玻璃底面（不重建网格）。</summary>
    public void SetBackdropBlur(double blur) => _card.SetBackdropBlur(blur);

    /// <summary>
    /// v1.18.0：把窗口从抓屏画面里排除（或恢复）。
    ///
    /// 卡片本体和它下面的阴影窗口都要排除：阴影是半透明黑，若留在抓屏画面里，
    /// 会被当成“背后的画面”一起模糊，卡片四周就会透出一圈发暗的脏边。
    /// 两个窗口分别调用，任一失败都不影响另一个。
    /// </summary>
    public bool SetCaptureExcluded(bool excluded)
    {
        if (_disposed || _source.IsDisposed) return false;
        _captureExcluded = excluded;
        bool ok = NativeMethods.TrySetCaptureExcluded(_source.Handle, excluded);
        var shadow = _shadow;
        if (shadow is not null) NativeMethods.TrySetCaptureExcluded(shadow.Handle, excluded);
        return ok;
    }

    /// <summary>v1.18.0：把一帧实时模糊画面交给卡片（后台线程已 Freeze）。</summary>
    public void SetLiveBlurFrame(System.Windows.Media.Imaging.BitmapSource? frame)
        => _card.SetLiveBlurFrame(frame);

    /// <summary>v1.18.0：透明度滑块专用——只换底色，不重建图标网格。</summary>
    public void SetCardBackground(System.Windows.Media.Brush background)
        => _card.SetCardBackground(background);

    /// <summary>
    /// 功能 8：重命名/Delete 键都需要键盘焦点。卡片窗口平时置底，
    /// 这里只请求激活以便接收键盘输入，Z 序仍由 WM_WINDOWPOSCHANGING 压到最底层。
    /// </summary>
    public void ActivateForInput()
    {
        if (_disposed || _source.IsDisposed) return;
        try
        {
            NativeMethods.SetForegroundWindow(_source.Handle);
            _card.Focus();
        }
        catch { }
    }

    /// <summary>v1.18.0：窗口位置/尺寸已更新。实时模糊据此刷新抓取矩形。</summary>
    public event Action? BoundsApplied;

    public event Action<BigFolderWindow, BigFolderModel, IconReference>? ItemActivated;
    public event Action<BigFolderWindow, BigFolderModel, IconReference, Point>? ItemContextMenuRequested;
    public event Action<BigFolderWindow, BigFolderModel>? ExpandRequested;
    public event Action<BigFolderWindow, BigFolderModel>? CardContextMenuRequested;
    public event Action<BigFolderWindow, BigFolderModel>? SelectionChanged;
    public event Action<BigFolderWindow, BigFolderModel>? FolderChanged;
    public event Action<BigFolderWindow, BigFolderModel, int, int, double, double>? ResizeCommitted;
    public event Action<BigFolderWindow, string[]>? FilesDropped;

    /// <summary>N1：拖动结束提交位置；App 负责最终钳制、参考线关闭和保存。</summary>
    public event Action<BigFolderWindow, BigFolderModel, double, double>? MoveCommitted;

    /// <summary>功能 8：卡片内 Delete 键请求删除；由 App 统一确认并保存。</summary>
    public event Action<BigFolderWindow, BigFolderModel>? DeleteRequested;

    /// <summary>功能 4：图标拖出后恢复桌面源项可见性（v1.14.1 带上松手坐标，用于跨卡片移动）。</summary>
    public event Action<BigFolderWindow, BigFolderModel, IconReference, Point>? ItemDraggedOut;

    /// <summary>v1.14.1：拖动中的指针坐标；App 用它高亮“松手会落入”的大文件夹。</summary>
    public event Action<BigFolderWindow, BigFolderModel, IconReference, Point>? ItemDragMoved;

    /// <summary>v1.14.1：拖动取消（Esc/捕获丢失），App 清掉跨卡片高亮。</summary>
    public event Action<BigFolderWindow, BigFolderModel>? ItemDragCanceled;

    /// <summary>
    /// 功能 2：卡片窗口永久置底。
    ///  - 所有 Z 序变化（点击、上下文菜单、激活）都在 WM_WINDOWPOSCHANGING 中改写为 HWND_BOTTOM；
    ///  - 失去激活时再补一次 HWND_BOTTOM，避免任何路径把卡片带到普通应用前面；
    ///  - 窗口 owner 仍尝试设为 Progman，保证 HWND_BOTTOM 不会沉到壁纸/桌面窗口之下。
    /// </summary>
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_disposed) return IntPtr.Zero;

        if (msg == NativeMethods.WM_WINDOWPOSCHANGING && lParam != IntPtr.Zero)
        {
            try
            {
                var pos = Marshal.PtrToStructure<NativeMethods.WINDOWPOS>(lParam);
                // 只有调用方要求改变 Z 序时才改写；SWP_NOZORDER 的移动/缩放保持原样。
                if ((pos.flags & NativeMethods.SWP_NOZORDER) == 0)
                {
                    pos.hwndInsertAfter = NativeMethods.HWND_BOTTOM;
                    Marshal.StructureToPtr(pos, lParam, fDeleteOld: false);
                }
            }
            catch
            {
                // 结构改写失败时不影响窗口继续工作；ApplyBounds 仍会主动置底。
            }
        }
        else if (msg == NativeMethods.WM_ACTIVATE &&
                 (wParam.ToInt32() & 0xFFFF) == NativeMethods.WA_INACTIVE)
        {
            // 修复 3：窗口失活时立即提交内联重命名。卡片窗口是独立 HwndSource，
            // 若它从未拿到键盘焦点，编辑框不会收到 LostKeyboardFocus，会一直停在
            // 名字上方（看起来就是“最新大文件夹的名字有一层半透明背景”）。
            _card.CommitRenameIfEditing();
            SendToBottom();
        }

        return IntPtr.Zero;
    }

    /// <summary>把卡片压到 Z 序底部；使用 SWP_NOACTIVATE 不抢焦点。</summary>
    private void SendToBottom()
    {
        if (_disposed || _source.IsDisposed) return;
        try
        {
            NativeMethods.SetWindowPos(
                _source.Handle,
                NativeMethods.HWND_BOTTOM,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);

            // 修复 3：卡片被压到 Z 序底部后，原本贴在它下面的阴影窗口会反转到卡片之上，
            // 那道 24px 模糊黑边正好压在卡片下沿与名字文字上，视觉上就是“名字有一层
            // 半透明背景”。每次置底后都把阴影重新贴回卡片正下方。
            _shadow?.PlaceBehind(_source.Handle);
        }
        catch { }
    }

    private void OnFolderPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.PropertyName is nameof(BigFolderModel.X) or nameof(BigFolderModel.Y)
            or nameof(BigFolderModel.Rows) or nameof(BigFolderModel.Columns)
            or nameof(BigFolderModel.ShowName) or nameof(BigFolderModel.NameFontSize)
            or nameof(BigFolderModel.NameFontFamily))
        {
            RequestApplyBounds();
        }
    }

    /// <summary>
    /// N1 拖动/尺寸变化时节流定位：同一渲染帧内多次属性变化只 SetWindowPos 一次，
    /// 避免每个鼠标移动事件都触发多次窗口重排。
    /// </summary>
    private void RequestApplyBounds()
    {
        if (_disposed || _boundsPending) return;
        _boundsPending = true;
        _source.Dispatcher.BeginInvoke(new Action(() =>
        {
            _boundsPending = false;
            if (!_disposed) ApplyBounds();
        }), DispatcherPriority.Render);
    }

    /// <summary>N3：开启/关闭阴影；关闭时彻底 Dispose 阴影窗口，不保留绘制资源。</summary>
    public void SetShadowEnabled(bool enabled)
    {
        if (_disposed) return;
        if (_shadowEnabled == enabled) return;
        _shadowEnabled = enabled;
        if (!enabled)
        {
            _shadow?.Dispose();
            _shadow = null;
        }
        else if (_shadow is null)
        {
            _shadow = new CardShadowWindow();
            // v1.18.0：阴影是在样式切换之后才建的（先关阴影、再开），
            // 补上当前的抓屏排除状态，否则会有一圈发暗的脏边被糊进卡片。
            if (_captureExcluded) NativeMethods.TrySetCaptureExcluded(_shadow.Handle, true);
            ApplyBounds();
        }
    }

    private double GetScale()
    {
        try
        {
            if (!_source.IsDisposed)
            {
                var dpi = NativeMethods.GetDpiForWindow(_source.Handle);
                if (dpi > 0) return dpi / 96.0;
            }
        }
        catch { }
        return GetSystemScale();
    }

    private static double GetSystemScale()
    {
        try
        {
            var systemDpi = NativeMethods.GetDpiForSystem();
            if (systemDpi > 0) return systemDpi / 96.0;
        }
        catch { }
        return 1.0;
    }

    private (int X, int Y) ToPhysical(double x, double y)
    {
        var scale = GetScale();
        return ((int)Math.Round(x * scale), (int)Math.Round(y * scale));
    }

    /// <summary>拖动预览：按卡片给出的新度量即时调整窗口大小与位置，不写模型。</summary>
    private void OnCardLayoutPreviewed(BigFolderCard card, CardMetrics metrics, double x, double y)
    {
        if (_disposed || _source.IsDisposed) return;
        _previewMetrics = metrics;
        _previewX = x;
        _previewY = y;
        ApplyBounds();
    }

    /// <summary>预览结束：丢掉临时度量，恢复按模型坐标定位。</summary>
    private void OnCardLayoutPreviewEnded(BigFolderCard card)
    {
        if (_disposed || _source.IsDisposed) return;
        _previewMetrics = null;
        ApplyBounds();
    }

    /// <summary>更新窗口位置/大小；模型坐标为 96 DPI 逻辑像素。</summary>
    public void ApplyBounds()
    {
        if (_disposed || _source.IsDisposed) return;
        try
        {
            // 预览期间用卡片给出的临时度量与位置；其余情况一律以模型为准。
            var metrics = _previewMetrics ?? _card.Metrics;
            var logicalX = _previewMetrics is null ? _folder.X : _previewX;
            var logicalY = _previewMetrics is null ? _folder.Y : _previewY;
            double scale = GetScale();
            var position = ToPhysical(logicalX, logicalY);
            NativeMethods.SetWindowPos(
                _source.Handle,
                // 功能 2：定位/缩放时也使用 HWND_BOTTOM，禁止任何一次 ApplyBounds 把卡片抬到前台。
                NativeMethods.HWND_BOTTOM,
                position.X,
                position.Y,
                Math.Max(1, (int)Math.Round(metrics.WindowWidth * scale)),
                Math.Max(1, (int)Math.Round(metrics.WindowHeight * scale)),
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER |
                (_visible ? NativeMethods.SWP_SHOWWINDOW : NativeMethods.SWP_HIDEWINDOW));

            // v1.14.0：玻璃的模糊底按卡片在屏幕上的最终位置取块。
            // 只改 ImageBrush 的 Viewbox，不重新解码/模糊壁纸，拖动时开销可忽略。
            _card.RefreshGlassBackdrop();

            // v1.9.0：定位日志。卡片“看不见”“跑到屏幕外”时，这一行能直接给出结论
            // （逻辑坐标 / 物理坐标 / 实际尺寸 / 缩放），不必再靠猜。
            if (_boundsLogPending)
            {
                _boundsLogPending = false;
                LogService.Info($"卡片定位：{_folder.Name} 逻辑=({logicalX:0},{logicalY:0}) " +
                                $"物理=({position.X},{position.Y}) " +
                                $"窗口={metrics.WindowWidth:0}×{metrics.WindowHeight:0} " +
                                $"卡片={metrics.CardWidth:0}×{metrics.CardHeight:0} scale={scale:0.##}");
            }

            if (_shadow is not null)
            {
                // 阴影窗口覆盖卡片可见区域 + 16px 模糊外扩；随后放到卡片下方。
                var cardRect = new Rect(
                    logicalX + CardMetrics.WindowMargin,
                    logicalY + CardMetrics.WindowMargin,
                    metrics.CardWidth,
                    metrics.CardHeight);
                _shadow.UpdateBounds(cardRect, scale, metrics.CornerRadius);
                _shadow.SetVisible(_visible);
                _shadow.PlaceBehind(_source.Handle);
            }

            // v1.18.0：通知宿主刷新实时模糊的抓取矩形。放在最后，
            // 保证这时窗口位置与卡片度量都已经是最终值。
            BoundsApplied?.Invoke();
        }
        catch (Exception ex)
        {
            LogService.Error("卡片窗口定位失败。", ex);
        }
    }

    public void SetVisible(bool visible)
    {
        if (_disposed || _source.IsDisposed) return;
        _visible = visible;
        NativeMethods.ShowWindow(_source.Handle, visible ? NativeMethods.SW_SHOWNOACTIVATE : NativeMethods.SW_HIDE);
        _shadow?.SetVisible(visible);
        if (visible) SendToBottom();
    }

    public bool IsHandleAlive => !_disposed && !_source.IsDisposed && NativeMethods.IsWindow(_source.Handle);

    /// <summary>v1.14.1：卡片当前是否显示（隐藏时不应命中“松手会落入”的判断）。</summary>
    public bool IsShown => !_disposed && !_source.IsDisposed && _visible && NativeMethods.IsWindow(_source.Handle);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _folder.PropertyChanged -= OnFolderPropertyChanged;
        _dropTarget?.Dispose();
        _dropTarget = null;
        _shadow?.Dispose();
        _shadow = null;
        try
        {
            if (NativeMethods.IsWindow(_source.Handle))
            {
                NativeMethods.ShowWindow(_source.Handle, NativeMethods.SW_HIDE);
            }
        }
        catch { }

        try
        {
            _source.RemoveHook(WndProc);
            _source.RootVisual = null;
            _card.Detach();
            _source.Dispose();
        }
        catch { }

        ItemActivated = null;
        ItemContextMenuRequested = null;
        ExpandRequested = null;
        CardContextMenuRequested = null;
        SelectionChanged = null;
        FolderChanged = null;
        ResizeCommitted = null;
        FilesDropped = null;
        MoveCommitted = null;
        DeleteRequested = null;
        ItemDraggedOut = null;
        GC.SuppressFinalize(this);
    }
}
