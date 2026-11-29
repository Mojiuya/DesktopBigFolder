// 文件：src\DesktopBigFolder\Views\ExpandedPanelWindow.xaml.cs
// 说明：全屏沉浸展开视图。单击卡片后整屏接管：模糊壁纸 + 居中大标题 + 图标网格 + 页码点，
//       图标从“卡片里那一格”飞到位；视图内可直接拖动图标重排。

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using DesktopBigFolder.Controls;
using DesktopBigFolder.Models;
using DesktopBigFolder.Services;

namespace DesktopBigFolder.Views;

/// <summary>
/// B3 展开视图（v1.7.0 重做）：不再是“桌面上的浮层窗口”，而是整屏沉浸式视图。
///
/// 为什么改：参考视频里点开大文件夹后，桌面其余内容全部隐去、壁纸变模糊、
/// 文件夹名放大成标题、图标散开到宽松的网格里，底部有页码点——这是“进入一个界面”，
/// 而不是“弹出一个窗口”。因此旧的窗口化面板（标题栏 + 关闭按钮 + 滚动区）被整体替换。
///
/// 职责边界：
///  - 只管展示、启动、右键、拖入文件、拖动重排；
///  - 顺序变更通过 <see cref="OrderChanged"/> 交给 App 落盘，视图自己不写配置；
///  - 拖出整个视图仍等价于“取出大文件夹”（与卡片内语义一致）。
/// </summary>
public partial class ExpandedPanelWindow : Window
{
    /// <summary>左右留白（DIP）：与 XAML 里 SlotCanvas 的 Margin 一致。</summary>
    private const double SideMargin = 96;

    /// <summary>标题行高度（按屏幕高度自适应，<see cref="ApplyChromeMetrics"/> 设置）。</summary>
    private double _titleRowHeight = 140;

    /// <summary>底部页码区高度（同上）。</summary>
    private double _footerRowHeight = 86;

    private BigFolderModel? _folder;
    private ShellIconService? _icons;
    private Rect _cardBounds = Rect.Empty;
    private bool _allowClose;
    private bool _locked;
    private bool _closing;

    /// <summary>v1.8.0：本次展开所在显示器的几何（整屏/工作区/DPI/刷新率）。</summary>
    private DisplayGeometry _display = DisplayGeometry.Primary;

    /// <summary>v1.8.0：本次展开使用的背景模糊半径（DIP）。</summary>
    private double _blurRadius = AppearanceLimits.DefaultPanelBlurRadius;

    /// <summary>v1.8.0：是否连任务栏一起模糊（v1.8.1 起：false = 任务栏保持清晰，以原始截图叠回原位）。</summary>
    private bool _blurTaskbar;

    /// <summary>v1.12.1：本次展开的“清晰底图”是否已用完并释放（只在展开首帧需要）。</summary>
    private bool _sharpConsumed;

    /// <summary>v1.9.0：图标遮罩形状，与卡片保持同一设置。</summary>
    private IconMask _iconMask = IconMask.None;

    /// <summary>当前页网格参数；每次打开、改尺寸、条目变化后重算。</summary>
    private ExpandedLayout _layout = ExpandedLayoutCalculator.Calculate(new Size(900, 640), 0);

    private int _page;
    private readonly List<ExpandedTile> _tiles = new();
    private Border? _dropIndicator;

    // 拖动重排状态
    private ExpandedTile? _dragTile;
    private IconReference? _dragItem;
    private int _dragOriginSlot = -1;
    private int _dragTargetSlot = -1;

    // ---- v1.13.0：跨页拖动 ----

    /// <summary>指针越过网格边缘多远算“想翻页”（DIP）。</summary>
    private const double PageFlipBand = 56;

    /// <summary>在翻页带停留多久翻一页（毫秒）。太短会在拖动途中误翻，太长又显得迟钝。
    /// v1.13.1：420 → 280。进入翻页带会先淡入一个箭头做预告，等待期因此“看得见”，可以更短。
    /// </summary>
    private const int PageFlipDelayMs = 280;

    /// <summary>预告箭头的尺寸（DIP）：细长的胶囊，几乎只看得见方向。</summary>
    private const double HintWidth = 40;
    private const double HintHeight = 96;

    /// <summary>箭头正常浓度（还能翻页时）。</summary>
    private const double HintOpacity = 0.9;

    /// <summary>箭头“到头了”的浓度：留着位置提示，但明显变淡。</summary>
    private const double HintDimOpacity = 0.32;

    /// <summary>
    /// 拖拽瓦片是否已被“摘出” <see cref="_tiles"/>、暂留在画布上。
    ///
    /// 翻页必须重建整页瓦片，而被拖的那张瓦片正握着鼠标捕获：
    /// 一旦把它从可视树里移除，WPF 会立即释放捕获并触发 LostMouseCapture，
    /// 拖动就会被判成“取消”。所以翻页前先把它从列表里摘出来留在画布上，
    /// 重建完再把基准槽位挪到新页，拖拽全程不断。
    /// </summary>
    private bool _dragTileDetached;

    /// <summary>当前等待翻页的方向：-1 上一页 / +1 下一页 / 0 不在翻页带。</summary>
    private int _flipDirection;

    /// <summary>边缘悬停翻页计时器（只有一个，按方向复用）。</summary>
    private DispatcherTimer? _flipTimer;

    /// <summary>v1.13.2：飞入动画结束后把瓦片从“位图缓存/线性采样”切回清晰渲染。</summary>
    private DispatcherTimer? _qualityTimer;

    /// <summary>v1.13.1：左右两个“翻页预告”箭头，首次用到时创建。</summary>
    private Border? _flipHintLeft;
    private Border? _flipHintRight;

    /// <summary>当前正在显示的箭头方向：0 = 都没显示。</summary>
    private int _flipHintShown;

    // ---- v1.14.1：拖到“放回桌面”投放区 ----

    /// <summary>投放区闪烁是否已经开始（只闪一次，不会因为指针抖动重播）。</summary>
    private bool _dropZoneFlashStarted;

    /// <summary>
    /// 已进入“桌面投放”模式：面板窗口淡到全透明但**不隐藏**。
    /// 不隐藏是为了保住鼠标捕获——一旦 Hide()，捕获立刻释放，
    /// 拖动会被判成取消，用户就没法把图标拖到别的卡片上了。
    /// </summary>
    private bool _desktopDropArmed;

    /// <summary>最近一次拖动的屏幕坐标（进入投放模式时给幽灵窗口定位）。</summary>
    private Point _lastDragScreenPoint;

    /// <summary>当前这一侧是否还能继续翻页（决定箭头是实心还是淡影）。</summary>
    private bool _flipHintAvailable = true;

    public ExpandedPanelWindow()
    {
        InitializeComponent();
        AllowDrop = true;
        DragOver += OnPanelDragOver;
        Drop += OnPanelDrop;
        // v1.9.0：置顶在**首帧之前**完成。原来是在 Show() 之后补一次 SetWindowPos，
        // 那会让窗口在已经可见的情况下重新排 Z 序，DWM 可能因此重绘一次（可见的闪）。
        SourceInitialized += (_, _) => MakeTopmostOverTaskbar();
        Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            HidePanel();
        };
    }

    public bool IsOpen => IsVisible;

    /// <summary>当前视图展示的文件夹，供保存/删除/关闭时比对。</summary>
    public BigFolderModel? OperatingFolder => _folder;

    public event Action<BigFolderModel, IconReference>? ItemActivated;
    public event Action<BigFolderModel, IconReference, Point>? ItemContextMenuRequested;
    public event Action<BigFolderModel, string[]>? FilesDropped;

    /// <summary>
    /// 图标被拖出整个视图并在外面松手（v1.14.1：带屏幕坐标）。
    /// App 先判断落点是否另一个大文件夹，是则移动条目，否则移回桌面。
    /// </summary>
    public event Action<BigFolderModel, IconReference, Point>? ItemDraggedOut;

    /// <summary>v1.14.1：拖动中的屏幕坐标；面板淡出后 App 用它高亮“松手会落入”的卡片。</summary>
    public event Action<BigFolderModel, IconReference, Point>? ItemDragMoved;

    /// <summary>v1.14.1：拖动被取消；App 清掉跨卡片高亮。</summary>
    public event Action<BigFolderModel>? ItemDragCanceled;

    /// <summary>视图内拖动改变了条目顺序；顺序即配置里的 Items 顺序，App 需要落盘。</summary>
    public event Action<BigFolderModel>? OrderChanged;

    /// <summary>托盘“锁定所有大文件夹”：锁定时仍可查看/打开，但禁止拖入、拖出与重排。</summary>
    public void SetLocked(bool locked)
    {
        _locked = locked;
        AllowDrop = !locked;
        foreach (var tile in _tiles) tile.CanDrag = !locked;
    }

    /// <summary>
    /// v1.9.0：展开视图的图标遮罩。已显示的瓦片立即换形状，之后再打开的页也用它。
    /// </summary>
    public void ApplyIconMask(IconMask mask)
    {
        _iconMask = mask;
        foreach (var tile in _tiles) tile.SetMask(mask);
    }

    /// <summary>
    /// 打开展开视图。
    /// </summary>
    /// <param name="display">卡片所在显示器的几何（整屏/工作区/DPI/刷新率）。</param>
    /// <param name="blurRadius">背景高斯模糊半径（DIP），0 表示不模糊。</param>
    /// <param name="blurTaskbar">是否连任务栏一起模糊（false 时任务栏以原始截图叠回原位、保持清晰）。</param>
    internal void ShowFor(BigFolderModel folder, ShellIconService icons, DisplayGeometry display,
        Rect? cardBounds = null, double blurRadius = AppearanceLimits.DefaultPanelBlurRadius,
        bool blurTaskbar = false)
    {
        // 上一次收起动画还没播完时先复位，避免它的完成回调把刚打开的视图又隐藏掉。
        if (_closing)
        {
            _closing = false;
            ResetVisualState();
        }

        _folder = folder;
        _icons = icons;
        _display = display ?? DisplayGeometry.Primary;
        _cardBounds = cardBounds is { Width: > 0, Height: > 0 } bounds ? bounds : Rect.Empty;
        _blurRadius = AppearanceLimits.ClampBlurRadius(blurRadius);
        _blurTaskbar = blurTaskbar;

        TitleText.Text = folder.DisplayTitle;

        // 覆盖范围：v1.8.1 起**始终铺满整块屏幕**（含任务栏区域）。
        //  - 模糊任务栏：任务栏像素参与同一次模糊，与桌面连成一片；
        //  - 不模糊任务栏：任务栏以展开前的截图叠回原位，保持清晰（窗口仍然把它盖住，
        //    因此不会出现“任务栏还活着、却在模糊背景上闪动”的割裂感）。
        var windowRect = _display.BoundsDip;
        Left = windowRect.Left;
        Top = windowRect.Top;
        Width = Math.Max(320, windowRect.Width);
        Height = Math.Max(240, windowRect.Height);

        // 内容（标题/网格/页码）始终限制在工作区内，避免图标压到任务栏底下。
        ContentLayer.Margin = _display.WorkAreaMargin;

        // 背景图铺满整个窗口：背景就是“整屏画面”，不存在第二块拼接。
        BackdropImage.Width = Width;
        BackdropImage.Height = Height;
        BackdropSharp.Width = Width;
        BackdropSharp.Height = Height;

        // 帧率跟随刷新率：每次展开都重新读一次，用户中途改刷新率也能立刻生效。
        FrameRateService.Detect();

        ApplyChromeMetrics();
        // 新的一次展开：清晰底图要重新生成（它在淡入完成后就被释放了）。
        // 视图已经开着（切换文件夹）时不必重建，避免无谓的整屏位图分配。
        if (!IsVisible) _sharpConsumed = false;
        // 视图已经开着（切换文件夹）时不能再抓屏，只能复用第一次抓到的任务栏像素。
        PrepareBackdrop(reuseCache: IsVisible);
        RecalculateLayout();
        _page = 0;
        BuildPage(0);

        if (!IsVisible)
        {
            PrepareOpenState();
            Opacity = 1;
            Show();
            PlayOpenAnimation();
            // 打开后记录一次真实几何：全屏视图依赖“窗口 = 屏幕/工作区”，
            // 多显示器/DPI 场景下这条日志是排查定位问题的第一手依据。
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    var dpi = VisualTreeHelper.GetDpi(this);
                    LogService.Info($"展开视图：窗口=({Left:0},{Top:0}) {ActualWidth:0}×{ActualHeight:0} " +
                                    $"dpi={dpi.DpiScaleX:0.##}（显示器={_display.DpiScale:0.##}）" +
                                    $" 画布={SlotCanvas.ActualWidth:0}×{SlotCanvas.ActualHeight:0} " +
                                    $"网格={_layout.Columns}×{_layout.Rows} 单元={_layout.CellWidth:0}×{_layout.CellHeight:0}" +
                                    $" 模糊={(_blurRadius > BackdropService.BlurThreshold ? $"{_blurRadius:0.#}dip" : "关闭")}" +
                                    $" 任务栏={(_blurTaskbar ? "一并模糊" : "保持清晰")}" +
                                    $" 帧率={FrameRateService.Fps}Hz");
                }
                catch (Exception ex)
                {
                    LogService.Warn($"展开视图几何探测失败：{ex.GetType().Name}");
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        Activate();
        Focus();
    }

    /// <summary>
    /// v1.8.0：确保展开视图压在任务栏之上。
    /// 任务栏（Shell_TrayWnd）自己也是 TOPMOST，仅靠 WPF 的 Topmost 在部分机型上会被它压住，
    /// 这里显式 SetWindowPos 到 HWND_TOPMOST 最前，不改尺寸与位置、不抢焦点。
    /// </summary>
    private void MakeTopmostOverTaskbar()
    {
        try
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;
            Native.NativeMethods.SetWindowPos(handle, Native.NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                Native.NativeMethods.SWP_NOMOVE | Native.NativeMethods.SWP_NOSIZE |
                Native.NativeMethods.SWP_NOACTIVATE);
        }
        catch (Exception ex)
        {
            LogService.Warn($"展开视图置顶失败：{ex.GetType().Name}");
        }
    }

    // ---------------------------------------------------------------------
    // 背景
    // ---------------------------------------------------------------------

    /// <summary>
    /// 背景：整屏**一张**高斯模糊位图（半径来自托盘滑块）——壁纸与任务栏在同一次模糊里，
    /// 因此屏幕上不会出现“桌面一段、任务栏一段”的分界线。
    /// 取不到壁纸（纯色桌面、权限受限）时退回强调色压暗的渐变，避免出现纯黑屏。
    ///
    /// v1.13.0：半径 0 = 关闭模糊。此时交给 <see cref="BackdropService"/> 按物理分辨率出图，
    /// 并且不再叠“清晰底图 + 模糊层淡入”那一套——背景本来就清晰，再淡入一次只会多占一张整屏位图。
    /// </summary>
    private void PrepareBackdrop(bool reuseCache = false)
    {
        bool needsBlur = BackdropService.NeedsBlur(_blurRadius);
        var backdrop = BackdropService.Create(_blurRadius, _display, _blurTaskbar, reuseCache);

        if (backdrop.Image is not null)
        {
            BackdropImage.Source = backdrop.Image;
            BackdropImage.Visibility = Visibility.Visible;
            BackdropFill.Fill = Brushes.Black;
        }
        else
        {
            BackdropImage.Source = null;
            BackdropImage.Visibility = Visibility.Collapsed;
            BackdropSharp.Source = null;
            BackdropSharp.Visibility = Visibility.Collapsed;
            var accent = Application.Current?.TryFindResource("AccentBrush") as SolidColorBrush;
            BackdropFill.Fill = BackdropService.CreateFallbackBrush(accent?.Color ?? Color.FromRgb(0x4C, 0xC2, 0xFF));
        }

        // v1.9.0：同一帧的清晰底图。展开动画的第一帧就靠它铺满屏幕，
        // 屏幕因此不会在“窗口已显示、模糊层还没画出来”之间闪一下桌面。
        // v1.12.1：模糊层淡入完成后这张图就用不上了，立刻释放（一整屏图层，约 20MB）。
        // v1.13.0：模糊关闭时不需要这一层（主图本身就是清晰的），直接清空。
        if (needsBlur && backdrop.Image is not null && !_sharpConsumed)
        {
            var sharp = BackdropService.CreateSharp(_display);
            if (sharp is not null)
            {
                BackdropSharp.Source = sharp;
                BackdropSharp.Visibility = Visibility.Visible;
            }
        }
        else if (!needsBlur)
        {
            BackdropSharp.Source = null;
            BackdropSharp.Visibility = Visibility.Collapsed;
            _sharpConsumed = true;
        }

        ApplyTaskbarOverlay(backdrop);
    }

    /// <summary>
    /// v1.8.1：任务栏不参与模糊时，把它展开前的截图 1:1 叠回屏幕上原本的位置。
    /// 叠的是像素而不是窗口，所以不会被任务栏自己抢焦点，也不会出现第二条边界。
    /// </summary>
    private void ApplyTaskbarOverlay(BackdropService.BackdropResult backdrop)
    {
        TaskbarImage.Source = null;
        TaskbarImage.Visibility = Visibility.Collapsed;
        if (backdrop.Taskbar is null) return;

        var rect = backdrop.TaskbarRect;
        if (rect.Width < 1 || rect.Height < 1) return;

        Canvas.SetLeft(TaskbarImage, rect.X);
        Canvas.SetTop(TaskbarImage, rect.Y);
        TaskbarImage.Width = rect.Width;
        TaskbarImage.Height = rect.Height;
        TaskbarImage.Source = backdrop.Taskbar;
        TaskbarImage.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// v1.8.1：托盘滑块改了模糊半径 / 任务栏开关后，视图正开着就立刻重出背景。
    /// 壁纸与任务栏像素都在缓存里，这里只重做合成与模糊，不再抓屏（抓到的是自己）。
    /// </summary>
    /// <summary>
    /// v1.10.0：壁纸变了之后重铺展开背景。
    ///
    /// 复用 reuseCache=true：任务栏截图必须是“展开前”那一份，
    /// 此时视图已经盖住任务栏，重新抓只会抓到自己的画面。
    /// 壁纸层是**窗口**像素，不受我们盖在上面影响，所以可以安全重抓。
    /// </summary>
    public void RefreshBackdropFromWallpaper()
    {
        if (!IsVisible) return;
        BackdropService.InvalidateWallpaper();
        PrepareBackdrop(reuseCache: true);
    }

    public void ApplyBlurSettings(double radius, bool blurTaskbar)    {
        radius = Math.Clamp(radius, 0, AppearanceLimits.MaxPanelBlurRadius);
        bool changed = Math.Abs(radius - _blurRadius) >= 0.01 || blurTaskbar != _blurTaskbar;
        _blurRadius = radius;
        _blurTaskbar = blurTaskbar;
        if (changed && IsVisible) PrepareBackdrop(reuseCache: true);
    }

    // ---------------------------------------------------------------------
    // 布局与内容
    // ---------------------------------------------------------------------

    /// <summary>
    /// 标题行、页码行高度与标题字号按屏幕尺寸自适应。
    /// 固定 140/86 在 1080p 上合适，但在 1392 高的超宽屏上标题会显得又小又贴顶。
    /// </summary>
    private void ApplyChromeMetrics()
    {
        // v1.8.0：窗口可能比工作区大（模糊任务栏时铺满整屏），
        // 比例必须按**内容区**算，否则任务栏那几十像素会让标题行偏高。
        var content = ContentSize();
        double titleRow = Math.Clamp(content.Height * 0.13, 110, 220);
        double footerRow = Math.Clamp(content.Height * 0.08, 70, 120);
        _titleRowHeight = titleRow;
        _footerRowHeight = footerRow;
        TitleRow.Height = new GridLength(titleRow);
        FooterRow.Height = new GridLength(footerRow);
        TitleText.FontSize = Math.Clamp(content.Width * 0.016, 26, 52);
    }

    /// <summary>内容区尺寸（DIP）：窗口尺寸减去工作区外边距。</summary>
    private Size ContentSize()
    {
        var margin = ContentLayer.Margin;
        double width = Math.Max(240, Width - margin.Left - margin.Right);
        double height = Math.Max(160, Height - margin.Top - margin.Bottom);
        return new Size(width, height);
    }

    private void RecalculateLayout()
    {
        var content = ContentSize();
        double width = Math.Max(240, content.Width - SideMargin * 2);
        double height = Math.Max(160, content.Height - _titleRowHeight - _footerRowHeight);
        _layout = ExpandedLayoutCalculator.Calculate(new Size(width, height), _folder?.Items.Count ?? 0);
        PositionFlipHints();
    }

    private int CountOnPage()
    {
        if (_folder is null) return 0;
        int start = _page * _layout.PerPage;
        return Math.Max(0, Math.Min(_layout.PerPage, _folder.Items.Count - start));
    }

    /// <summary>
    /// 按当前页重建全部瓦片。每次重建都会解绑旧瓦片的事件，避免泄漏。
    /// </summary>
    /// <param name="page">目标页（会被钳到合法范围）。</param>
    /// <param name="preserveDragTile">
    /// true = 保留正在被拖动的瓦片：把它从瓦片列表摘出、留在画布上。
    /// 跨页拖动翻页时用，否则移除它会丢失鼠标捕获、拖动被迫中断。
    /// </param>
    private void BuildPage(int page, bool preserveDragTile = false)
    {
        if (preserveDragTile && _dragTile is not null && _tiles.Remove(_dragTile))
            _dragTileDetached = true;

        _page = Math.Clamp(page, 0, Math.Max(0, _layout.PageCount - 1));
        ClearTiles();
        UpdateDots();

        if (_folder is null || _icons is null) return;
        if (_folder.Items.Count == 0)
        {
            SlotCanvas.Children.Add(CreateEmptyHint());
            KeepDragTileOnTop();
            EnsureDropIndicator();
            return;
        }

        int start = _page * _layout.PerPage;
        int count = CountOnPage();
        for (int slot = 0; slot < count; slot++)
        {
            int index = start + slot;
            var item = _folder.Items[index];
            // 被拖的条目已经以“浮动瓦片”的形式留在画布上，这里不再重复画一个。
            if (_dragTileDetached && ReferenceEquals(item, _dragItem)) continue;

            EnsureIcon(item);

            var tile = new ExpandedTile(item, _layout.IconSize) { CanDrag = !_locked };
            var center = ExpandedLayoutCalculator.SlotCenter(_layout, slot);
            tile.Place(
                center.X - _layout.CellWidth / 2,
                center.Y - _layout.CellHeight / 2,
                _layout.CellWidth,
                _layout.CellHeight);
            tile.ApplyIcon(item.Icon);
            tile.SetMask(_iconMask);

            tile.Activated += OnTileActivated;
            tile.ContextMenuRequested += OnTileContextMenu;
            tile.DragStarted += OnTileDragStarted;
            tile.DragMoved += OnTileDragMoved;
            tile.DragDropped += OnTileDragDropped;
            tile.DragCanceled += OnTileDragCanceled;

            _tiles.Add(tile);
            SlotCanvas.Children.Add(tile);
        }

        KeepDragTileOnTop();
        EnsureDropIndicator();
    }

    /// <summary>把“浮动的拖拽瓦片”压回最上层并保证它还在画布上（翻页重建后会走这里）。</summary>
    private void KeepDragTileOnTop()
    {
        if (!_dragTileDetached || _dragTile is null) return;
        if (_dragTile.Parent is null) SlotCanvas.Children.Add(_dragTile);
        Panel.SetZIndex(_dragTile, 500);
    }

    private void ClearTiles()
    {
        foreach (var tile in _tiles)
        {
            tile.Activated -= OnTileActivated;
            tile.ContextMenuRequested -= OnTileContextMenu;
            tile.DragStarted -= OnTileDragStarted;
            tile.DragMoved -= OnTileDragMoved;
            tile.DragDropped -= OnTileDragDropped;
            tile.DragCanceled -= OnTileDragCanceled;
            tile.Detach();
            SlotCanvas.Children.Remove(tile);
        }
        _tiles.Clear();

        // 空目录提示也要清掉，否则翻页/刷新后会叠在一起。
        for (int i = SlotCanvas.Children.Count - 1; i >= 0; i--)
        {
            if (SlotCanvas.Children[i] is TextBlock) SlotCanvas.Children.RemoveAt(i);
        }
    }

    private FrameworkElement CreateEmptyHint()
    {
        return new TextBlock
        {
            Text = "这个大文件夹还是空的。\n可以直接把桌面图标拖进来——原文件不会被移动。",
            FontSize = 15,
            Foreground = (Brush)new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)),
            TextAlignment = TextAlignment.Center,
            LineHeight = 26,
            Width = Math.Max(320, Width - SideMargin * 2),
            TextWrapping = TextWrapping.Wrap
        }.Also(hint =>
        {
            Canvas.SetLeft(hint, 0);
            Canvas.SetTop(hint, (_layout.OriginY + _layout.GridHeight / 2) - 40);
        });
    }

    private void UpdateDots()
    {
        PageDots.Children.Clear();
        if (_layout.PageCount <= 1)
        {
            PageDots.Visibility = Visibility.Collapsed;
            return;
        }

        PageDots.Visibility = Visibility.Visible;
        for (int i = 0; i < _layout.PageCount; i++)
        {
            int captured = i;
            var dot = new Ellipse
            {
                Width = i == _page ? 9 : 7,
                Height = i == _page ? 9 : 7,
                Margin = new Thickness(5, 0, 5, 0),
                Fill = new SolidColorBrush(Color.FromArgb(i == _page ? (byte)0xF0 : (byte)0x66, 0xFF, 0xFF, 0xFF)),
                Cursor = Cursors.Hand
            };
            dot.MouseLeftButtonDown += (_, e) => e.Handled = true;
            dot.MouseLeftButtonUp += (_, e) =>
            {
                if (captured != _page) GoToPage(captured);
                e.Handled = true;
            };
            PageDots.Children.Add(dot);
        }
    }

    private void GoToPage(int page)
    {
        int target = Math.Clamp(page, 0, Math.Max(0, _layout.PageCount - 1));
        if (target == _page) return;
        int delta = target > _page ? 1 : -1;
        BuildPage(target);
        AnimatePageEnter(delta);
    }

    private void AnimatePageEnter(int direction)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        for (int i = 0; i < _tiles.Count; i++)
        {
            var tile = _tiles[i];
            tile.Opacity = 0;
            var offset = tile.OffsetTransform;
            offset.BeginAnimation(TranslateTransform.XProperty,
                Fx(new DoubleAnimation(direction * 36, 0, TimeSpan.FromMilliseconds(240))
                {
                    EasingFunction = ease,
                    BeginTime = TimeSpan.FromMilliseconds(i * 10)
                }));
            tile.BeginAnimation(OpacityProperty,
                Fx(new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
                {
                    BeginTime = TimeSpan.FromMilliseconds(i * 10)
                }));
        }
    }

    private void EnsureDropIndicator()
    {
        if (_dropIndicator is null)
        {
            _dropIndicator = new Border
            {
                IsHitTestVisible = false,
                CornerRadius = new CornerRadius(20),
                BorderThickness = new Thickness(1.5),
                Visibility = Visibility.Collapsed
            };
        }

        if (_dropIndicator.Parent is null) SlotCanvas.Children.Add(_dropIndicator);
        Panel.SetZIndex(_dropIndicator, 400);
        ApplyIndicatorStyle();
    }

    private void ApplyIndicatorStyle()
    {
        var accent = Application.Current?.TryFindResource("AccentBrush") as SolidColorBrush
                     ?? new SolidColorBrush(Color.FromRgb(0x4C, 0xC2, 0xFF));
        var fill = new SolidColorBrush(Color.FromArgb(0x3A, accent.Color.R, accent.Color.G, accent.Color.B));
        if (fill.CanFreeze) fill.Freeze();
        var border = new SolidColorBrush(Color.FromArgb(0xE0, accent.Color.R, accent.Color.G, accent.Color.B));
        if (border.CanFreeze) border.Freeze();
        _dropIndicator!.Background = fill;
        _dropIndicator.BorderBrush = border;
    }

    private void ShowIndicator(int slot)
    {
        EnsureDropIndicator();
        var center = ExpandedLayoutCalculator.SlotCenter(_layout, slot);
        _dropIndicator!.Width = Math.Max(24, _layout.CellWidth - 18);
        _dropIndicator.Height = Math.Max(24, _layout.CellHeight - 18);
        Canvas.SetLeft(_dropIndicator, center.X - _dropIndicator.Width / 2);
        Canvas.SetTop(_dropIndicator, center.Y - _dropIndicator.Height / 2);
        _dropIndicator.Visibility = Visibility.Visible;
    }

    private void HideIndicator()
    {
        if (_dropIndicator is not null) _dropIndicator.Visibility = Visibility.Collapsed;
    }

    // ---------------------------------------------------------------------
    // 展开 / 收起动效
    // ---------------------------------------------------------------------

    /// <summary>
    /// 每个瓦片的飞入起点：卡片里那一格的中心 + 卡片里的图标大小。
    /// 超出卡片可见大图标数量的条目（缩略区/溢出）统一从卡片中心出发。
    /// </summary>
    private (double Scale, Vector Offset) FlightFor(int itemIndex, int slot)
    {
        var center = ExpandedLayoutCalculator.SlotCenter(_layout, slot);
        if (_folder is null || _cardBounds.IsEmpty)
            return (1, new Vector(0, 0));

        var visible = _folder.Layout.VisibleLargeCount;
        var cardCenter = ExpandedLayoutCalculator.CardSlotCenter(
            _cardBounds, _folder.Columns, itemIndex, visible);

        // 屏幕坐标 → 画布坐标：画布原点是 (Left + SideMargin, Top + TitleRowHeight)。
        var inCanvas = new Point(
            cardCenter.X - Left - SideMargin,
            cardCenter.Y - Top - _titleRowHeight);

        double cell = Math.Max(1, (_cardBounds.Width - CardMetrics.PaddingSize * 2) / Math.Max(1, _folder.Columns));
        double cardIcon = Math.Max(1, cell * 0.56);
        return (
            ExpandedLayoutCalculator.StartScale(cardIcon, _layout.IconSize),
            ExpandedLayoutCalculator.StartOffset(inCanvas, center));
    }

    private void PrepareOpenState()
    {
        // v1.9.0：整层**不再**从全透明淡入。全透明期间用户看到的是真实桌面，
        // 这正是“展开时屏幕闪一下”的来源。现在首帧就铺满画面（清晰底图 + 模糊图），
        // 只让模糊图自己在清晰图上淡入，屏幕上不会出现空档。
        RootLayer.BeginAnimation(OpacityProperty, null);
        RootLayer.Opacity = 1;

        BackdropImage.BeginAnimation(OpacityProperty, null);
        // v1.13.0：关闭模糊时背景已经是清晰的最终图，不做“从 0 淡入”，
        // 否则展开瞬间会先露出清晰底图再淡到同一张图，多一次无意义的合成。
        BackdropImage.Opacity = BackdropService.NeedsBlur(_blurRadius) ? 0 : 1;

        TitleText.BeginAnimation(OpacityProperty, null);
        TitleText.Opacity = 0;
        if (TitleText.RenderTransform is TranslateTransform titleOffset)
        {
            titleOffset.BeginAnimation(TranslateTransform.YProperty, null);
            titleOffset.Y = 18;
        }

        int start = _page * _layout.PerPage;
        for (int i = 0; i < _tiles.Count; i++)
        {
            var (scale, offset) = FlightFor(start + i, i);
            var tile = _tiles[i];
            // v1.13.2：飞入期间走“位图缓存 + 线性采样”，动画结束后再切回高质量采样。
            tile.SetFastAnimation(true);
            tile.Opacity = 0;
            tile.ScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            tile.ScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            tile.ScaleTransform.ScaleX = scale;
            tile.ScaleTransform.ScaleY = scale;
            tile.ResetOffset();
            tile.OffsetTransform.X = offset.X;
            tile.OffsetTransform.Y = offset.Y;
        }

        RestoreQualityAfterFlight();
    }

    /// <summary>
    /// v1.13.2：飞入动画结束后把“快速通道”关掉（位图缓存清空、图标恢复高质量采样）。
    /// 用计时器而不是动画 Completed，是因为 20 多个瓦片的动画错峰启动、完成时间不一，
    /// 只等最后一个既简单又不会漏。
    /// </summary>
    private void RestoreQualityAfterFlight()
    {
        _qualityTimer ??= new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(620)
        };
        _qualityTimer.Stop();
        _qualityTimer.Tick -= OnQualityTimerTick;
        _qualityTimer.Tick += OnQualityTimerTick;
        _qualityTimer.Start();
    }

    private void OnQualityTimerTick(object? sender, EventArgs e)
    {
        _qualityTimer?.Stop();
        foreach (var tile in _tiles) tile.SetFastAnimation(false);
    }

    private void PlayOpenAnimation()
    {
        StartAnimationProbe();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        // 模糊层在清晰底图上淡入：视觉上是“画面渐渐失焦”，而不是“桌面消失再出现”。
        // 关闭模糊（半径 0）时没有“失焦”这一步，直接显示最终画面。
        if (!BackdropService.NeedsBlur(_blurRadius))
        {
            BackdropImage.BeginAnimation(OpacityProperty, null);
            BackdropImage.Opacity = 1;
        }
        else
        {
            var fade = Fx(new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            fade.Completed += (_, _) =>
            {
                // 整屏已被模糊层完全覆盖，清晰底图不再参与合成。置空后 WPF 会释放它的渲染表面，
                // 面板保持打开期间少一张整屏位图；下次展开前的 PrepareBackdrop 会重新生成。
                _sharpConsumed = true;
                BackdropSharp.Visibility = Visibility.Collapsed;
                BackdropSharp.Source = null;
            };
            BackdropImage.BeginAnimation(OpacityProperty, fade);
        }

        TitleText.BeginAnimation(OpacityProperty,
            Fx(new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = ease,
                BeginTime = TimeSpan.FromMilliseconds(40)
            }));
        if (TitleText.RenderTransform is TranslateTransform titleOffset)
        {
            titleOffset.BeginAnimation(TranslateTransform.YProperty,
                Fx(new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(320))
                {
                    EasingFunction = ease,
                    BeginTime = TimeSpan.FromMilliseconds(40)
                }));
        }

        int start = _page * _layout.PerPage;
        for (int i = 0; i < _tiles.Count; i++)
        {
            var (scale, offset) = FlightFor(start + i, i);
            var tile = _tiles[i];
            var delay = TimeSpan.FromMilliseconds(40 + i * 14);

            tile.ScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty,
                Fx(new DoubleAnimation(scale, 1, TimeSpan.FromMilliseconds(340))
                { EasingFunction = ease, BeginTime = delay }));
            tile.ScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty,
                Fx(new DoubleAnimation(scale, 1, TimeSpan.FromMilliseconds(340))
                { EasingFunction = ease, BeginTime = delay }));
            tile.OffsetTransform.BeginAnimation(TranslateTransform.XProperty,
                Fx(new DoubleAnimation(offset.X, 0, TimeSpan.FromMilliseconds(340))
                { EasingFunction = ease, BeginTime = delay }));
            tile.OffsetTransform.BeginAnimation(TranslateTransform.YProperty,
                Fx(new DoubleAnimation(offset.Y, 0, TimeSpan.FromMilliseconds(340))
                { EasingFunction = ease, BeginTime = delay }));
            tile.BeginAnimation(OpacityProperty,
                Fx(new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
                { BeginTime = delay }));
        }
    }

    /// <summary>
    /// 展开动画的帧率探针（v1.13.2）：动画期间数 CompositionTarget.Rendering 的次数，
    /// 结束时写一行日志。掉帧会直接体现在“平均 X ms/帧”上（60Hz 屏理想值 ≈16.7），
    /// 用来客观验证“启用图标遮罩后是否还卡”。
    /// </summary>
    private void StartAnimationProbe()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        int frames = 0;
        EventHandler? onFrame = null;
        onFrame = (_, _) =>
        {
            frames++;
            if (watch.ElapsedMilliseconds < 520) return;
            CompositionTarget.Rendering -= onFrame;
            double average = frames > 0 ? watch.Elapsed.TotalMilliseconds / frames : 0;
            LogService.Info($"展开动画：{frames} 帧 / {watch.ElapsedMilliseconds} ms" +
                            $"（平均 {average:0.0} ms/帧，图标遮罩={IconMaskGeometry.DisplayName(_iconMask)}，" +
                            $"图标数={_tiles.Count}）。");
        };
        CompositionTarget.Rendering += onFrame;
    }

    /// <summary>把所有动画停掉并复位到最终态（收起结束、重复打开前都会调用）。</summary>
    private void ResetVisualState()
    {
        // v1.14.1：投放模式会把整个窗口淡到 0，复位时必须一起恢复。
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;

        RootLayer.BeginAnimation(OpacityProperty, null);
        RootLayer.Opacity = 1;

        BackdropImage.BeginAnimation(OpacityProperty, null);
        BackdropImage.Opacity = 1;

        TitleText.BeginAnimation(OpacityProperty, null);
        TitleText.Opacity = 1;
        if (TitleText.RenderTransform is TranslateTransform titleOffset)
        {
            titleOffset.BeginAnimation(TranslateTransform.YProperty, null);
            titleOffset.Y = 0;
        }

        foreach (var tile in _tiles)
        {
            tile.BeginAnimation(OpacityProperty, null);
            tile.Opacity = 1;
            tile.SetFastAnimation(false);
            tile.ScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            tile.ScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            tile.ScaleTransform.ScaleX = 1;
            tile.ScaleTransform.ScaleY = 1;
            tile.ResetOffset();
        }
        HideIndicator();
    }

    public void HidePanel()
    {
        LogService.Info($"展开视图：收起请求（可见={IsVisible}, 动画中={_closing}）。");
        // v1.16.2：收起时先关共享提示，避免提示框悬在正在缩回的图标上。
        Controls.HoverTip.Cancel();
        if (!IsVisible || _closing) return;
        _closing = true;
        ResetDragState();

        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        int start = _page * _layout.PerPage;

        for (int i = 0; i < _tiles.Count; i++)
        {
            var (scale, offset) = FlightFor(start + i, i);
            var tile = _tiles[i];
            var delay = TimeSpan.FromMilliseconds(i * 6);
            tile.ScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty,
                Fx(new DoubleAnimation(scale, TimeSpan.FromMilliseconds(240))
                { EasingFunction = ease, BeginTime = delay }));
            tile.ScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty,
                Fx(new DoubleAnimation(scale, TimeSpan.FromMilliseconds(240))
                { EasingFunction = ease, BeginTime = delay }));
            tile.OffsetTransform.BeginAnimation(TranslateTransform.XProperty,
                Fx(new DoubleAnimation(offset.X, TimeSpan.FromMilliseconds(240))
                { EasingFunction = ease, BeginTime = delay }));
            tile.OffsetTransform.BeginAnimation(TranslateTransform.YProperty,
                Fx(new DoubleAnimation(offset.Y, TimeSpan.FromMilliseconds(240))
                { EasingFunction = ease, BeginTime = delay }));
            tile.BeginAnimation(OpacityProperty,
                Fx(new DoubleAnimation(0, TimeSpan.FromMilliseconds(220))
                { EasingFunction = ease, BeginTime = delay }));
        }

        TitleText.BeginAnimation(OpacityProperty,
            Fx(new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease }));

        var fade = Fx(new DoubleAnimation(0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = ease,
            BeginTime = TimeSpan.FromMilliseconds(60)
        });
        fade.Completed += (_, _) =>
        {
            // 动画期间若又被重新打开（_closing 已被复位），这次回调不再隐藏。
            if (!_closing) return;
            _closing = false;
            Hide();
            ResetVisualState();
            // v1.16.0：弃用 ClearCache()——它会把整屏模糊结果一起丢掉，下次展开重算。
            // ReleaseFrames 只归还物理分辨率的大帧，保留最终图，展开时直接命中。
            BackdropService.ReleaseFrames();
        };
        RootLayer.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>应用退出时允许真正关闭，释放窗口资源。</summary>
    public void CloseForExit()
    {
        _allowClose = true;
        Close();
    }

    public void Refresh()
    {
        if (_folder is null || _icons is null || !IsVisible) return;
        TitleText.Text = _folder.DisplayTitle;
        ApplyChromeMetrics();
        RecalculateLayout();
        BuildPage(Math.Min(_page, Math.Max(0, _layout.PageCount - 1)));
    }

    // ---------------------------------------------------------------------
    // 图标交互
    // ---------------------------------------------------------------------

    private void OnTileActivated(IconReference item)
    {
        if (_folder is not null) ItemActivated?.Invoke(_folder, item);
    }

    private void OnTileContextMenu(IconReference item, Point screenPoint)
    {
        if (_folder is not null) ItemContextMenuRequested?.Invoke(_folder, item, screenPoint);
    }

    private void EnsureIcon(IconReference item)
    {
        if (_icons is null || item.Icon is not null) return;
        var path = !string.IsNullOrWhiteSpace(item.TargetPath) ? item.TargetPath! : item.SourcePath;
        var icon = _icons.GetIcon(path, item.IconPath, item.IconIndex);
        if (icon is not null) item.Icon = icon;
    }

    // ---------------------------------------------------------------------
    // 视图内拖动排序
    // ---------------------------------------------------------------------

    private void OnTileDragStarted(IconReference item)
    {
        if (_locked || _folder is null) return;
        _dragItem = item;
        _dragTile = _tiles.FirstOrDefault(t => ReferenceEquals(t.Item, item));
        _dragTileDetached = false;
        _dragOriginSlot = _folder.Items.IndexOf(item) - _page * _layout.PerPage;
        _dragTargetSlot = _dragOriginSlot;
        if (_dragOriginSlot >= 0) ShowIndicator(_dragOriginSlot);
        // v1.14.1：每次拖动都从“正常模式”开始，投放区淡入待命。
        _desktopDropArmed = false;
        _dropZoneFlashStarted = false;
        _lastDragScreenPoint = PointToScreen(new Point(0, 0));
        DesktopDropZone.BeginAnimation(OpacityProperty, null);
        DesktopDropZone.Opacity = 0;
        FadeHint(DesktopDropZone, 1, 160);
        LogService.Info($"展开视图：开始拖动 {item.DisplayName}（第 {_page + 1} 页，槽位 {_dragOriginSlot + 1}）。");
    }

    private void OnTileDragMoved(IconReference item, Point screenPoint)
    {
        if (!ReferenceEquals(_dragItem, item) || _folder is null) return;

        _lastDragScreenPoint = screenPoint;

        // v1.14.1：已经进入“桌面投放”模式——面板是透明的，拖动只剩幽灵窗口在跟手；
        // 这里不再算落点/翻页，只把坐标交给 App 去做卡片高亮。
        if (_desktopDropArmed)
        {
            DragGhostWindow.MoveTo(screenPoint, VisualTreeHelper.GetDpi(this));
            ItemDragMoved?.Invoke(_folder, item, screenPoint);
            return;
        }

        Point local;
        try { local = SlotCanvas.PointFromScreen(screenPoint); }
        catch { return; }

        int count = CountOnPage();
        if (count == 0)
        {
            HideIndicator();
            _dragTargetSlot = -1;
            return;
        }

        // 落在网格之外时取“最近的一格”：高亮不会闪没，翻页也有个稳定的起点。
        int slot = ExpandedLayoutCalculator.SlotFromPoint(_layout, local);
        if (slot < 0) slot = NearestSlot(local);
        slot = Math.Clamp(slot, 0, count - 1);

        _dragTargetSlot = slot;
        ShowIndicator(slot);

        // v1.13.0：拖到网格左右两侧的空白里＝想换页。
        UpdatePageFlip(local.X);

        // v1.14.1：进入屏幕下方的“放回桌面”投放区 → 闪两下后自动淡出面板。
        if (!_dropZoneFlashStarted && IsInsideDropZone(screenPoint)) BeginDropZoneFlash();
    }

    // ---------------------------------------------------------------------
    // v1.14.1：拖到下方投放区 → 回到桌面 / 改投别的大文件夹
    // ---------------------------------------------------------------------

    /// <summary>指针是否落在投放区（外扩 16 DIP，稍微好瞄准一点）。</summary>
    private bool IsInsideDropZone(Point screenPoint)
    {
        if (DesktopDropZone.ActualWidth <= 0 || DesktopDropZone.ActualHeight <= 0) return false;
        try
        {
            var local = DesktopDropZone.PointFromScreen(screenPoint);
            const double pad = 16;
            return local.X >= -pad && local.Y >= -pad &&
                   local.X <= DesktopDropZone.ActualWidth + pad &&
                   local.Y <= DesktopDropZone.ActualHeight + pad;
        }
        catch { return false; }
    }

    /// <summary>
    /// 投放区闪两下（1→0.3→1→0.3→1），闪完把面板淡出。
    /// “先闪再收”是刻意的：直接消失会让人以为程序崩了，
    /// 闪两下等于确认“我知道你想放回桌面，正在让开”。
    /// </summary>
    private void BeginDropZoneFlash()
    {
        if (_dropZoneFlashStarted) return;
        _dropZoneFlashStarted = true;
        LogService.Info("展开视图：指针进入“放回桌面”投放区，闪烁两下后自动淡出面板。");

        var flash = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(760)
        };
        flash.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromPercent(0)));
        flash.KeyFrames.Add(new LinearDoubleKeyFrame(0.28, KeyTime.FromPercent(0.16)));
        flash.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromPercent(0.36)));
        flash.KeyFrames.Add(new LinearDoubleKeyFrame(0.28, KeyTime.FromPercent(0.60)));
        flash.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromPercent(0.80)));
        flash.KeyFrames.Add(new LinearDoubleKeyFrame(0.72, KeyTime.FromPercent(1)));
        flash.Completed += (_, _) => ArmDesktopDrop();

        DesktopDropZone.BeginAnimation(OpacityProperty, flash);
    }

    /// <summary>
    /// 淡出面板但保持窗口可见（Opacity=0），以便继续持有鼠标捕获。
    /// 同时弹一个“幽灵图标”跟手，否则用户看不到自己正在拖的东西。
    /// </summary>
    private void ArmDesktopDrop()
    {
        if (_desktopDropArmed || _dragTile is null || _dragItem is null) return;
        _desktopDropArmed = true;
        HideFlipHint();
        HideIndicator();

        try
        {
            DragGhostWindow.Begin(_dragItem, _lastDragScreenPoint, VisualTreeHelper.GetDpi(this));
        }
        catch (Exception ex)
        {
            LogService.Warn($"投放跟随窗口创建失败：{ex.GetType().Name}");
        }

        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        BeginAnimation(OpacityProperty, fade);
        LogService.Info("展开视图：面板已淡出，可直接松手回桌面或拖到另一个大文件夹。");
    }

    /// <summary>立即收起（不播淡出动画）：投放模式下面板本来就是透明的，再淡一次会闪。</summary>
    private void HidePanelInstant()
    {
        BeginAnimation(OpacityProperty, null);
        Opacity = 0;
        _closing = false;
        Hide();
        ResetVisualState();
        // v1.16.0：同上，只释放大帧、保留结果缓存。
        BackdropService.ReleaseFrames();
    }

    /// <summary>把网格外的点钳回网格边缘，取出它对应的槽位。</summary>
    private int NearestSlot(Point local)
    {
        double x = Math.Clamp(local.X, _layout.OriginX + 1, _layout.OriginX + Math.Max(2, _layout.GridWidth) - 1);
        double y = Math.Clamp(local.Y, _layout.OriginY + 1, _layout.OriginY + Math.Max(2, _layout.GridHeight) - 1);
        return ExpandedLayoutCalculator.SlotFromPoint(_layout, new Point(x, y));
    }

    // ---------------------------------------------------------------------
    // v1.13.0：跨页拖动
    // ---------------------------------------------------------------------

    /// <summary>
    /// 根据指针的横向位置决定是否进入“翻页带”，并起停计时器、显隐预告箭头。
    /// v1.13.1：箭头只看“指针在不在带里”，翻页才看“还有没有下一页”。
    /// 这样在最后一页停住时箭头不会一闪就没，而是**变淡**表示“到头了”。
    /// </summary>
    private void UpdatePageFlip(double contentX)
    {
        int direction = ExpandedLayoutCalculator.PageFlipDirection(_layout, contentX, PageFlipBand);

        if (direction == 0)
        {
            if (_flipDirection != 0)
            {
                _flipDirection = 0;
                StopFlipTimer();
            }
            HideFlipHint();
            return;
        }

        bool canFlip = direction < 0 ? _page > 0 : _page < _layout.PageCount - 1;

        if (direction != _flipDirection)
        {
            _flipDirection = direction;
            LogService.Info($"展开视图：指针进入{(direction > 0 ? "右" : "左")}侧翻页带，" +
                            (canFlip
                                ? $"{PageFlipDelayMs} ms 后翻页（当前第 {_page + 1}/{_layout.PageCount} 页）。"
                                : "已是尽头，不再翻页。"));
        }

        ShowFlipHint(direction, canFlip);

        if (!canFlip)
        {
            StopFlipTimer();
            return;
        }

        // 方向没变时也要把计时器续上：翻过一页后计时器停了，用户还停在带里就该继续翻。
        if (_flipTimer is null || !_flipTimer.IsEnabled) StartFlipTimer();
    }

    private void StartFlipTimer()
    {
        if (_flipTimer is null)
        {
            _flipTimer = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(PageFlipDelayMs)
            };
            _flipTimer.Tick += (_, _) => OnFlipTick();
        }
        if (!_flipTimer.IsEnabled) _flipTimer.Start();
    }

    private void StopFlipTimer() => _flipTimer?.Stop();

    // ---- v1.13.1：翻页预告箭头 ----

    /// <summary>
    /// 进入翻页带时淡入一个箭头，说明“停一下就会翻页”。
    /// 有了这个预告，等待时间才敢压到 280 ms：用户看到箭头出现，就知道接下来会发生什么，
    /// 而不是面对一个“松手也不动、动也不动”的静止画面。
    /// </summary>
    /// <param name="direction">-1 左侧 / +1 右侧。</param>
    /// <param name="available">那一侧还有页面可翻；false 时只留一层淡影，表示已经到头。</param>
    private void ShowFlipHint(int direction, bool available)
    {
        if (direction == 0)
        {
            HideFlipHint();
            return;
        }

        EnsureFlipHints();
        PositionFlipHints();

        double target = available ? HintOpacity : HintDimOpacity;
        var show = direction > 0 ? _flipHintRight! : _flipHintLeft!;

        if (_flipHintShown != direction)
        {
            _flipHintShown = direction;
            _flipHintAvailable = available;
            FadeHint(direction > 0 ? _flipHintLeft : _flipHintRight, 0, 90);
            FadeHint(show, target, 150);
            return;
        }

        // 同一侧、只是“还能翻 ↔ 到头了”变了：只调浓淡，不重播淡入。
        if (_flipHintAvailable != available)
        {
            _flipHintAvailable = available;
            FadeHint(show, target, 140);
        }
    }

    private void HideFlipHint()
    {
        if (_flipHintShown == 0 && _flipHintLeft is null) return;
        _flipHintShown = 0;
        FadeHint(_flipHintLeft, 0, 110);
        FadeHint(_flipHintRight, 0, 110);
    }

    private static void FadeHint(UIElement? hint, double target, int milliseconds)
    {
        if (hint is null) return;
        // 先把上一段动画摘掉再取基准值：否则取到的永远是动画中的瞬时值，淡入会“卡”在半路。
        hint.BeginAnimation(OpacityProperty, null);
        double from = hint.Opacity;
        hint.Opacity = target;
        hint.BeginAnimation(OpacityProperty,
            Fx(new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(milliseconds))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            }));
    }

    private void EnsureFlipHints()
    {
        if (_flipHintLeft is not null) return;
        _flipHintLeft = CreateFlipHint(pointLeft: true);
        _flipHintRight = CreateFlipHint(pointLeft: false);
        FlipHints.Children.Add(_flipHintLeft);
        FlipHints.Children.Add(_flipHintRight);
    }

    /// <summary>箭头本体：一层几乎看不见的圆角底 + 两道发白的折线。</summary>
    private static Border CreateFlipHint(bool pointLeft)
    {
        var border = new Border
        {
            Width = HintWidth,
            Height = HintHeight,
            CornerRadius = new CornerRadius(HintWidth / 2),
            // 深色胶囊 + 白色折线：浅色壁纸和深色壁纸上都看得清。
            Background = new SolidColorBrush(Color.FromArgb(0x2A, 0x00, 0x00, 0x00)),
            Opacity = 0,
            IsHitTestVisible = false
        };
        if (border.Background is SolidColorBrush brush && brush.CanFreeze) brush.Freeze();

        double cy = HintHeight / 2;
        double tip = pointLeft ? 12 : HintWidth - 12;
        double tail = pointLeft ? 22 : HintWidth - 22;
        var figure = new PathFigure
        {
            StartPoint = new Point(tail, cy - 11),
            IsClosed = false,
            IsFilled = false
        };
        figure.Segments.Add(new LineSegment(new Point(tip, cy), true));
        figure.Segments.Add(new LineSegment(new Point(tail, cy + 11), true));

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        geometry.Freeze();

        var brushStroke = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF));
        if (brushStroke.CanFreeze) brushStroke.Freeze();

        border.Child = new Path
        {
            Data = geometry,
            Stroke = brushStroke,
            StrokeThickness = 2.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        return border;
    }

    /// <summary>
    /// 把箭头摆到网格左右两侧的空白里（也就是翻页带所在的位置），纵向居中于图标区。
    /// 网格几乎贴边时箭头会退到屏幕内沿，避免被裁掉。
    /// </summary>
    private void PositionFlipHints()
    {
        if (_flipHintLeft is null || _flipHintRight is null) return;

        var content = ContentSize();
        double gridLeft = SideMargin + _layout.OriginX;
        double gridRight = SideMargin + _layout.OriginX + Math.Max(0, _layout.GridWidth);
        double rowHeight = Math.Max(HintHeight, content.Height - _titleRowHeight - _footerRowHeight);
        double top = Math.Max(0, (rowHeight - HintHeight) / 2);

        // 尽量贴近网格边（离边界 12 DIP），但不越过屏幕安全区。
        double left = Math.Clamp(gridLeft - HintWidth - 12, 8, Math.Max(8, content.Width - HintWidth - 8));
        double right = Math.Clamp(gridRight + 12, 8, Math.Max(8, content.Width - HintWidth - 8));

        Canvas.SetLeft(_flipHintLeft, left);
        Canvas.SetTop(_flipHintLeft, top);
        Canvas.SetLeft(_flipHintRight, right);
        Canvas.SetTop(_flipHintRight, top);
    }

    /// <summary>在翻页带停留够久：翻一页；继续停留则按同一节奏继续翻（可连续扫过多页）。</summary>
    private void OnFlipTick()
    {
        if (_flipDirection == 0 || _dragTile is null || _folder is null)
        {
            StopFlipTimer();
            return;
        }

        int target = _page + _flipDirection;
        if (target < 0 || target >= _layout.PageCount)
        {
            StopFlipTimer();
            return;
        }

        FlipPageDuringDrag(target);
    }

    /// <summary>
    /// 翻页但**不打断拖动**：保留被拖的瓦片（见 <see cref="_dragTileDetached"/>），
    /// 重建新页后把它的基准槽位挪到新页的同一格，并用 <see cref="ExpandedTile.ShiftDragOrigin"/>
    /// 把按下点平移同样的量——视觉位置不变，后续移动也不会跳。
    /// </summary>
    private void FlipPageDuringDrag(int target)
    {
        var tile = _dragTile;
        if (_folder is null || tile is null) return;

        double oldX = Canvas.GetLeft(tile);
        double oldY = Canvas.GetTop(tile);
        if (double.IsNaN(oldX)) oldX = 0;
        if (double.IsNaN(oldY)) oldY = 0;
        double oldCenterX = oldX + tile.Width / 2;
        double oldCenterY = oldY + tile.Height / 2;
        int slot = Math.Clamp(_dragTargetSlot, 0, Math.Max(0, _layout.PerPage - 1));

        BuildPage(target, preserveDragTile: true);

        var center = ExpandedLayoutCalculator.SlotCenter(_layout, slot);
        tile.Place(center.X - _layout.CellWidth / 2, center.Y - _layout.CellHeight / 2,
            _layout.CellWidth, _layout.CellHeight);
        tile.ShiftDragOrigin(new Vector(center.X - oldCenterX, center.Y - oldCenterY));

        int count = CountOnPage();
        _dragTargetSlot = count > 0 ? Math.Clamp(slot, 0, count - 1) : -1;
        if (_dragTargetSlot >= 0) ShowIndicator(_dragTargetSlot);

        LogService.Info($"展开视图：跨页拖动翻到第 {_page + 1}/{_layout.PageCount} 页" +
                        $"（目标第 {_dragTargetSlot + 1} 格）。");
    }

    private void OnTileDragDropped(IconReference item, Point screenPoint, bool insideWindow)
    {
        // v1.14.1：投放模式下面板是透明的一整屏，insideWindow 永远为 true，
        // 必须先走这条分支：落点由 App 用屏幕坐标判断（另一个大文件夹 or 桌面）。
        if (_desktopDropArmed)
        {
            var dropFolder = _folder;
            _desktopDropArmed = false;
            DragGhostWindow.End();
            ResetDragState();
            HidePanelInstant();
            LogService.Info($"展开视图：投放模式松手，落点 ({screenPoint.X:0},{screenPoint.Y:0})。");
            if (dropFolder is not null) ItemDraggedOut?.Invoke(dropFolder, item, screenPoint);
            return;
        }

        var tile = _dragTile;
        var folder = _folder;
        bool detached = _dragTileDetached;
        int target = _dragTargetSlot;
        LogService.Info($"展开视图：松手（第 {_page + 1} 页，目标槽位 {target + 1}，窗口内={insideWindow}）。");

        ResetDragState();

        if (tile is null || folder is null) return;

        if (!insideWindow)
        {
            // 拖出整个视图 = 取出大文件夹（与卡片内“拖到卡片外”同义）。
            if (detached) SlotCanvas.Children.Remove(tile);
            tile.SetDraggingVisual(false);
            tile.ResetOffset();
            ItemDraggedOut?.Invoke(folder, item, screenPoint);
            return;
        }

        int from = folder.Items.IndexOf(item);
        if (from < 0)
        {
            if (detached) SlotCanvas.Children.Remove(tile);
            return;
        }

        int fromPage = ExpandedLayoutCalculator.PageOf(from, _layout);
        int count = CountOnPage();
        bool crossPage = _page != fromPage;

        int to = from;
        if (target >= 0 && count > 0)
        {
            to = ExpandedLayoutCalculator.DropTargetIndex(_layout, _page,
                Math.Min(target, count - 1), folder.Items.Count);
        }

        // 同页拖回原位：什么都不用改，飘着的瓦片滑回格子即可。
        if (!crossPage && to == from)
        {
            if (detached)
            {
                // 兜底：理论上同页不会翻页，这里仍按“重建当前页”处理，避免留下浮动瓦片。
                SlotCanvas.Children.Remove(tile);
                BuildPage(_page);
            }
            else
            {
                AnimateSnapBack(tile);
            }
            return;
        }

        // 记录旧位置，重建后让每个图标“滑”到新格子，而不是瞬移。
        var before = CaptureTileCenters();
        if (detached) SlotCanvas.Children.Remove(tile);
        folder.Items.Move(from, to);
        folder.NotifyItemsChanged();
        LogService.Info($"展开视图排序：{item.DisplayName} 由第 {from + 1} 位移到第 {to + 1} 位" +
                        $"（第 {fromPage + 1} 页 → 第 {ExpandedLayoutCalculator.PageOf(to, _layout) + 1} 页）。");

        // 跨页后条目属于新的一页，视图跟着它过去，用户能看到它落在哪。
        BuildPage(ExpandedLayoutCalculator.PageOf(to, _layout));
        ApplySlideFrom(before);
        OrderChanged?.Invoke(folder);
    }

    private void OnTileDragCanceled(IconReference item)
    {
        var tile = _dragTile;
        bool detached = _dragTileDetached;
        int page = _page;
        if (_folder is not null)
        {
            int index = _folder.Items.IndexOf(item);
            if (index >= 0) page = ExpandedLayoutCalculator.PageOf(index, _layout);
        }

        ResetDragState();
        if (_folder is not null) ItemDragCanceled?.Invoke(_folder);
        if (tile is null) return;
        tile.SetDraggingVisual(false);
        if (detached)
        {
            // 取消时可能已经翻到别的页：回到条目所在的页，别让用户“找不到它了”。
            SlotCanvas.Children.Remove(tile);
            BuildPage(page);
            return;
        }
        AnimateSnapBack(tile);
    }

    private void ResetDragState()
    {
        // 翻页留下的“浮动瓦片”必须在这里收掉，否则它会一直停留在画布上。
        if (_dragTileDetached && _dragTile is not null)
        {
            SlotCanvas.Children.Remove(_dragTile);
            _dragTile.Detach();
        }

        _dragItem = null;
        _dragTile = null;
        _dragOriginSlot = -1;
        _dragTargetSlot = -1;
        _dragTileDetached = false;
        _flipDirection = 0;
        StopFlipTimer();
        HideFlipHint();
        HideIndicator();

        // v1.14.1：投放模式的收尾。面板可能被淡到 0（透明但仍在捕获鼠标），
        // 这里必须把不透明度恢复，否则下次展开会是一整屏“看不见”的窗口。
        _desktopDropArmed = false;
        _dropZoneFlashStarted = false;
        DesktopDropZone.BeginAnimation(OpacityProperty, null);
        DesktopDropZone.Opacity = 0;
        DragGhostWindow.End();
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
    }

    /// <summary>
    /// v1.8.0：给动画设定“按当前刷新率采样”的帧率。所有动画都经过这里，
    /// 保证 60Hz 屏按 60fps、144Hz 屏按 144fps 采样，而不是一律 60fps。
    /// </summary>
    private static DoubleAnimation Fx(DoubleAnimation animation) => FrameRateService.Apply(animation);

    private static void AnimateSnapBack(ExpandedTile tile)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var offset = tile.OffsetTransform;
        offset.BeginAnimation(TranslateTransform.XProperty,
            Fx(new DoubleAnimation(0, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease }));
        offset.BeginAnimation(TranslateTransform.YProperty,
            Fx(new DoubleAnimation(0, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease }));
    }

    private Dictionary<IconReference, Point> CaptureTileCenters()
    {
        var centers = new Dictionary<IconReference, Point>();
        foreach (var tile in _tiles)
        {
            centers[tile.Item] = new Point(
                Canvas.GetLeft(tile) + tile.Width / 2,
                Canvas.GetTop(tile) + tile.Height / 2);
        }
        return centers;
    }

    private void ApplySlideFrom(Dictionary<IconReference, Point> before)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        foreach (var tile in _tiles)
        {
            if (!before.TryGetValue(tile.Item, out var oldCenter)) continue;
            var newCenter = new Point(
                Canvas.GetLeft(tile) + tile.Width / 2,
                Canvas.GetTop(tile) + tile.Height / 2);
            var delta = oldCenter - newCenter;
            if (Math.Abs(delta.X) < 0.5 && Math.Abs(delta.Y) < 0.5) continue;

            tile.ResetOffset();
            tile.OffsetTransform.X = delta.X;
            tile.OffsetTransform.Y = delta.Y;
            tile.OffsetTransform.BeginAnimation(TranslateTransform.XProperty,
                Fx(new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease }));
            tile.OffsetTransform.BeginAnimation(TranslateTransform.YProperty,
                Fx(new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease }));
        }
    }

    // ---------------------------------------------------------------------
    // 窗口级交互
    // ---------------------------------------------------------------------

    private void OnBackdropClick(object sender, MouseButtonEventArgs e)
    {
        // 图标按下时已把事件标记为 Handled，因此能走到这里的都是空白处点击。
        LogService.Info("展开视图：点击空白处收起。");
        HidePanel();
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_layout.PageCount <= 1) return;

        // 拖动中滚轮也能翻页：手里拿着图标时不必等边缘悬停计时，直接换页。
        if (_dragTile is not null)
        {
            int target = Math.Clamp(_page + (e.Delta < 0 ? 1 : -1), 0, Math.Max(0, _layout.PageCount - 1));
            if (target != _page) FlipPageDuringDrag(target);
            e.Handled = true;
            return;
        }

        GoToPage(_page + (e.Delta < 0 ? 1 : -1));
        e.Handled = true;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                HidePanel();
                e.Handled = true;
                break;
            case Key.Right:
            case Key.PageDown:
                GoToPage(_page + 1);
                e.Handled = true;
                break;
            case Key.Left:
            case Key.PageUp:
                GoToPage(_page - 1);
                e.Handled = true;
                break;
        }
    }

    private void OnPanelDragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_locked && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnPanelDrop(object sender, DragEventArgs e)
    {
        if (_locked)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        if (_folder is not null && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            FilesDropped?.Invoke(_folder, files);
            e.Handled = true;
        }
    }
}

/// <summary>极小的“就地配置”辅助，避免为一个赋值写三行语句。</summary>
internal static class FrameworkElementExtensions
{
    public static T Also<T>(this T element, Action<T> configure)
    {
        configure(element);
        return element;
    }
}
