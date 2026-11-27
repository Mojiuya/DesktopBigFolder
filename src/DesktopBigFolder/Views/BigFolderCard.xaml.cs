// 文件：src\DesktopBigFolder\Views\BigFolderCard.xaml.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DesktopBigFolder.Controls;
using DesktopBigFolder.Models;
using DesktopBigFolder.Services;

namespace DesktopBigFolder.Views;

/// <summary>
/// 一个大文件夹卡片控件。只负责视觉与卡片内交互，不直接读写配置文件；
/// 数据变更通过事件交给 App/窗口层统一保存。
///
/// B1 的重排完全委托给 <see cref="GridLayoutCalculator"/>；本控件不自行计算编号。
/// </summary>
public partial class BigFolderCard : UserControl
{
    private readonly List<IconTile> _tiles = new();
    private BigFolderModel? _folder;
    private ShellIconService? _icons;
    private Rect _workArea;
    private bool _rebuilding;
    private bool _dragHighlight;
    private bool _renaming;
    private bool _cancelRename;
    private bool _locked;
    private bool _showItemNames;
    private double _nameBackgroundOpacity;

    /// <summary>
    /// 当前卡片调色板。卡片位于独立 HwndSource，收不到 Application.Resources 的
    /// 变更通知，因此由 App 显式下发；为 null 时退回资源查找（首帧/自测场景）。
    /// </summary>
    private CardPalette? _palette;

    /// <summary>v1.7.0：当前皮肤。只影响圆角与表面质感，随调色板一起下发。</summary>
    /// <summary>v1.9.0：图标遮罩形状（全局设置，卡片只负责应用）。</summary>
    private IconMask _mask = IconMask.None;

    /// <summary>v1.8.0：全局圆角缩放（0 = 直角，1 = 皮肤标准圆角），同样随调色板下发。</summary>
    private double _radiusScale = AppearanceLimits.MaxCornerRadiusScale;

    private CardMetrics _metrics = CardMetrics.Calculate(3, 3, new Rect(0, 0, 1920, 1080), true);

    private Border? _resizeGrip;
    private Point _resizeStartScreen;
    private int _resizeStartRows;
    private int _resizeStartColumns;
    private double _resizeStartX;
    private double _resizeStartY;
    private string _resizeDirection = string.Empty;
    private bool _resizing;

    /// <summary>
    /// 拖动开始时的单元格步长与度量。
    /// 预览会不断改写 <see cref="_metrics"/>，而档位推导必须以起始步长为基准，
    /// 否则每变一档步长就跟着变，dragging 会越拖越飘。
    /// </summary>
    private double _resizeStartCellSize;
    private CardMetrics _resizeStartMetrics = CardMetrics.Calculate(3, 3, new Rect(0, 0, 1920, 1080), true);

    /// <summary>
    /// 拖动改行列时的临时布局。非 null 时 <see cref="BuildGrid"/> 用它替代模型布局，
    /// 从而在“还没松手、模型尚未改动”的阶段就能实时重排图标。
    /// </summary>
    private GridLayoutResult? _previewLayout;

    /// <summary>当前预览的行列数；用于判断档位是否真的变化，避免每帧重建。</summary>
    private int _previewRows;
    private int _previewColumns;

    /// <summary>
    /// 预览重排前每个条目在图中的中心点。重建网格后据此做一次位移动画，
    /// 让图标“滑”到新格子，而不是瞬间跳过去。
    /// </summary>
    private Dictionary<IconReference, Point>? _slideFrom;

    /// <summary>拖动改行列时触发：携带新度量与预览位置，宿主窗口据此即时改窗口大小。</summary>
    public event Action<BigFolderCard, CardMetrics, double, double>? LayoutPreviewed;

    /// <summary>预览结束（松手或取消）：宿主窗口恢复按模型坐标定位。</summary>
    public event Action<BigFolderCard>? LayoutPreviewEnded;

    // N1：卡片内部空白处的移动拖动状态；与 C1 的边缘缩放状态完全分离。
    private bool _movePressed;
    private bool _moving;

    /// <summary>
    /// 本次按下是否落在名字区域。名字的单击语义是“选中 / 再次单击改名”，
    /// 不能顺带触发展开，否则改名入口会被展开视图抢走。
    /// </summary>
    private bool _pressOnName;
    private Point _moveStartScreen;
    private Point _movePressPoint;
    private double _moveStartX;
    private double _moveStartY;

    /// <summary>
    /// 图标拖动排序时的落点高亮（v1.6.0 需求 2）。
    /// 作为 CellGrid 的最后一个子元素盖在目标格上；IsHitTestVisible=false，
    /// 既不影响命中，也不会中断正在进行的拖动。
    /// </summary>
    private readonly Border _dropIndicator = new()
    {
        IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        Visibility = Visibility.Collapsed
    };

    public BigFolderCard()
    {
        InitializeComponent();
        Loaded += (_, _) => Rebuild();
        foreach (var grip in ResizeGrips.Children.OfType<Border>())
        {
            grip.PreviewMouseLeftButtonDown += OnResizeGripDown;
            grip.PreviewMouseMove += OnResizeGripMove;
            grip.PreviewMouseLeftButtonUp += OnResizeGripUp;
        }

        // N1：只挂在卡片表面上；图标、缩略区、名字和 8px 边缘热区都会被过滤掉。
        CardBorder.PreviewMouseLeftButtonDown += OnCardMoveDown;
        CardBorder.PreviewMouseMove += OnCardMoveMove;
        CardBorder.PreviewMouseLeftButtonUp += OnCardMoveUp;

        // v1.14.0：玻璃表面的悬停提亮（wisland 的 hover 反馈）。
        // 只改 GlassSurface.Hover 这个依赖属性，不碰布局、不改命中范围。
        CardBorder.MouseEnter += (_, _) => AnimateGlassHover(1.0);
        CardBorder.MouseLeave += (_, _) => AnimateGlassHover(0.0);
        CardBorder.LostMouseCapture += OnCardMoveLostCapture;

        // 修复 3：焦点离开卡片（切应用、点其他卡片、弹出菜单）时提交内联重命名，
        // 避免编辑框长期停在名字位置，形成“名字上的半透明背景”。
        IsKeyboardFocusWithinChanged += (_, _) =>
        {
            if (!IsKeyboardFocusWithin) CommitRenameIfEditing();
        };
    }

    public BigFolderModel? Folder => _folder;
    public CardMetrics Metrics => _metrics;

    /// <summary>锁定状态：由托盘全局开关控制，卡片只读取并阻止编辑动作。</summary>
    public bool IsLocked => _locked;

    /// <summary>原生拖放目标在 DragEnter 时查询，锁定时返回 false 以显示“禁止”光标。</summary>
    public bool CanAcceptDrop => !_locked;

    /// <summary>
    /// 统一注入全局外观/锁定状态。由 BigFolderWindow 在创建时调用，
    /// 之后托盘切换通过 SetLocked/SetShowItemNames/SetNameBackgroundOpacity 增量更新。
    /// </summary>
    public void Configure(bool locked, bool showItemNames, double nameBackgroundOpacity)
    {
        _locked = locked;
        _showItemNames = showItemNames;
        _nameBackgroundOpacity = Math.Clamp(
            double.IsFinite(nameBackgroundOpacity) ? nameBackgroundOpacity : 0, 0, 1);
        ApplyLockVisual();
        ApplyNameBackground();
        if (_folder is not null) Rebuild();
    }

    /// <summary>托盘“锁定所有大文件夹”开关；即时禁止移动、缩放、重命名、拖入/拖出和删除。</summary>
    public void SetLocked(bool locked)
    {
        if (_locked == locked) return;
        _locked = locked;
        if (locked && _renaming)
        {
            _cancelRename = true;
            CommitRename();
        }
        ApplyLockVisual();
    }

    /// <summary>托盘“显示图标名字”开关；重建格子以重新分配图标/文字高度。</summary>
    public void SetShowItemNames(bool visible)
    {
        if (_showItemNames == visible) return;
        _showItemNames = visible;
        Rebuild();
    }

    /// <summary>托盘“文字黑色背景”连续滑块；只更新名字胶囊背景，不重建整张卡片。</summary>
    public void SetNameBackgroundOpacity(double opacity)
    {
        var value = Math.Clamp(double.IsFinite(opacity) ? opacity : 0, 0, 1);
        if (Math.Abs(_nameBackgroundOpacity - value) < 0.0001) return;
        _nameBackgroundOpacity = value;
        ApplyNameBackground();
    }

    /// <summary>
    /// 主题切换后把调色板显式应用到本卡片（含已存在的旧卡片）。
    ///
    /// 为什么不能只靠 DynamicResource：卡片跑在独立 HwndSource 里，
    /// 该 HwndSource 不在 Application.Windows 中，资源字典值被替换时不会向这棵
    /// 视觉树广播 ResourcesChanged，DynamicResource 也就不会重新求值。
    /// 这里直接赋本地值 + 重建网格，确保新旧卡片用的是同一套画刷。
    /// </summary>
    public void ApplyTheme(CardPalette palette)
    {
        _palette = palette;
        _radiusScale = AppearanceLimits.ClampCornerScale(palette.CornerRadiusScale);
        CardBorder.Background = palette.Background;
        CardStroke.BorderBrush = palette.Border;

        // v1.14.0：液态玻璃层。没有任何玻璃画刷时退回旧底色（向后兼容/降级）。
        ApplyGlass(palette);

        // 名字编辑框只在重命名瞬间出现，随菜单/系统明暗走；显式取值避免旧资源引用。
        NameEditor.Background = (Brush)Application.Current.Resources["MenuBackgroundBrush"];
        NameEditor.Foreground = (Brush)Application.Current.Resources["TextPrimaryBrush"];
        NameEditor.BorderBrush = (Brush)Application.Current.Resources["AccentBrush"];

        Rebuild();
        UpdateSelectionVisual();
        InvalidateVisual();
    }

    // ---------------------------------------------------------------------
    // v1.14.0：液态毛玻璃（配方参考 wisland 的 glass.py / theme.py / island.py）
    // ---------------------------------------------------------------------

    /// <summary>
    /// 把调色板里的玻璃画刷应用到玻璃层。没有玻璃配方（GlassTint=null）时
    /// 折叠玻璃层并恢复旧的不透明底色——降级路径与改造前完全一致。
    /// </summary>
    private void ApplyGlass(CardPalette palette)
    {
        if (palette.GlassTint is null)
        {
            Glass.Visibility = Visibility.Collapsed;
            CardBorder.Background = palette.Background;
            return;
        }

        Glass.Visibility = Visibility.Visible;
        // 底色完全交给玻璃层：Border 自己再铺一层半透明底，两层叠加会把
        // 模糊纹理会成一片灰，也看不见背后的壁纸。
        CardBorder.Background = Brushes.Transparent;
        Glass.SetBrushes(
            palette.GlassTint,
            palette.GlassSheen,
            palette.GlassRim,
            palette.GlassOutline,
            palette.GlassHover);
        RefreshGlassBackdrop();
    }

    /// <summary>
    /// 刷新玻璃的模糊底：取全屏共享的壁纸瓦片（约 1/8 缩略 + 两次模糊），
    /// 按卡片在屏幕上的位置裁出自己那一块。
    ///
    /// 与 wisland 的 Backdrop.brush_for 同一思路：位图只有一张，卡片只改
    /// ImageBrush 的 Viewbox，因此拖动/多卡片都不会触发重新截图或重新模糊。
    /// 卡片位置、分辨率、壁纸变化后调用。
    /// </summary>
    public void RefreshGlassBackdrop()
    {
        if (_folder is null || Glass.Visibility != Visibility.Visible) return;

        if (GlassBackdropService.Get() is not { } tile)
        {
            // 纯色桌面 / 壁纸读取失败：只留色调层，玻璃仍然成立。
            Glass.Backdrop = null;
            return;
        }

        var screen = tile.Screen;
        double x = _folder.X + CardMetrics.WindowMargin;
        double y = _folder.Y + CardMetrics.WindowMargin;
        double w = _metrics.CardWidth;
        double h = _metrics.CardHeight;

        // 副屏卡片不做跨屏映射：取错区域比不取更糟，直接退回色调层。
        if (!screen.Contains(new Point(x + w / 2, y + h / 2)))
        {
            Glass.Backdrop = null;
            return;
        }

        Glass.Backdrop = tile.Image;
        Glass.BackdropSource = new Rect(
            Math.Clamp((x - screen.X) / screen.Width, 0, 1),
            Math.Clamp((y - screen.Y) / screen.Height, 0, 1),
            Math.Clamp(w / screen.Width, 0, 1),
            Math.Clamp(h / screen.Height, 0, 1));
    }

    /// <summary>悬停提亮：120ms 缓出，鼠标划过时不会闪。</summary>
    private void AnimateGlassHover(double target)
    {
        var animation = new DoubleAnimation(target, TimeSpan.FromMilliseconds(120))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        Glass.BeginAnimation(GlassSurface.HoverProperty, animation);
    }

    /// <summary>
    /// 按下反馈：只提亮，不缩放。卡片同时承担拖动、拉伸与单击启动，
    /// 任何缩放都会让命中点漂移——wisland 的“压扁”只适合纯展示的胶囊。
    /// </summary>
    private void SetGlassPress(bool pressed)
    {
        var animation = new DoubleAnimation(pressed ? 1.0 : 0.0,
            TimeSpan.FromMilliseconds(pressed ? 90 : 160));
        Glass.BeginAnimation(GlassSurface.PressProperty, animation);
    }

    /// <summary>
    /// v1.9.0：设置图标遮罩。卡片内的图标与缩略格都换成同一形状。
    /// 遮罩只改 OpacityMask，不动格子尺寸，所以这里用一次重建把已存在的瓦片也刷过来。
    /// </summary>
    public void SetIconMask(IconMask mask)
    {
        if (_mask == mask) return;
        _mask = mask;
        Rebuild();
    }

    /// <summary>
    /// 兼容旧调用点：有调色板时按调色板刷新，否则仅重新绑定资源引用。
    /// </summary>
    public void RefreshTheme()
    {
        if (_palette is not null)
        {
            ApplyTheme(_palette);
            return;
        }

        CardBorder.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
        CardStroke.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
        NameText.SetResourceReference(TextElement.ForegroundProperty, "NameForegroundBrush");
        NameOutlineLeft.SetResourceReference(TextElement.ForegroundProperty, "NameOutlineBrush");
        NameOutlineRight.SetResourceReference(TextElement.ForegroundProperty, "NameOutlineBrush");
        NameOutlineTop.SetResourceReference(TextElement.ForegroundProperty, "NameOutlineBrush");
        NameOutlineBottom.SetResourceReference(TextElement.ForegroundProperty, "NameOutlineBrush");
        NameEditor.SetResourceReference(Control.BackgroundProperty, "MenuBackgroundBrush");
        NameEditor.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        NameEditor.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
        ApplyNameBackground();
        UpdateSelectionVisual();
        foreach (var tile in _tiles)
            tile.RefreshTheme();
        InvalidateVisual();
    }

    public event Action<BigFolderModel, IconReference>? ItemActivated;
    public event Action<BigFolderModel, IconReference, Point>? ItemContextMenuRequested;
    public event Action<BigFolderModel>? ExpandRequested;
    public event Action<BigFolderModel>? CardContextMenuRequested;
    public event Action<BigFolderModel>? SelectionChanged;
    public event Action<BigFolderModel>? FolderChanged;
    public event Action<BigFolderModel, int, int, double, double>? ResizeCommitted;
    public event Action<string[]>? FilesDropped;

    /// <summary>Delete 键请求删除大文件夹；由 App 统一弹确认框并保存。</summary>
    public event Action<BigFolderModel>? DeleteRequested;

    /// <summary>
    /// 图标被拖出卡片并在卡片外松手（v1.14.1：带屏幕坐标）。
    /// App 先看落点是不是另一个大文件夹卡片：是则移动条目，否则才“取出到桌面”。
    /// </summary>
    public event Action<BigFolderModel, IconReference, Point>? ItemDraggedOut;

    /// <summary>
    /// v1.14.1：拖动过程中指针的屏幕坐标（卡片外也在内）。
    /// App 用它高亮“当前悬停的大文件夹”，让用户知道松手会移动到哪里。
    /// </summary>
    public event Action<BigFolderModel, IconReference, Point>? ItemDragMoved;

    /// <summary>v1.14.1：拖动被取消（Esc/捕获丢失）；App 要把跨卡片高亮清掉。</summary>
    public event Action<BigFolderModel>? ItemDragCanceled;

    /// <summary>N1：释放拖动后提交最终位置，由 App 统一钳制并保存。</summary>
    public event Action<BigFolderModel, double, double>? MoveCommitted;

    /// <summary>
    /// v1.6.0 需求 2：卡片内图标顺序被拖动改变。
    /// 顺序即配置文件里的 Items 顺序，App 收到后需要落盘。
    /// </summary>
    public event Action<BigFolderModel>? OrderChanged;

    /// <summary>N1：吸附参考线变化；参数为屏幕 DIP，null 表示该方向不显示。</summary>
    public event Action<double?, double?>? GuidesChanged;

    /// <summary>
    /// N1 吸附回调，由 App 注入；参数为卡片矩形和“是否按 Alt 临时关闭吸附”。
    /// 不注入时保持自由移动，不影响便携/自测场景。
    /// </summary>
    public Func<Rect, bool, SnapResult>? SnapProvider { get; set; }

    /// <summary>
    /// 卡片互斥约束（v1.6.0 需求 3）：由 App 注入，输入候选的**窗口矩形**（屏幕 DIP），
    /// 返回一个不与其他卡片重叠、且仍在工作区内的矩形。
    /// 不注入时保持自由移动（自测/无宿主场景）。
    /// </summary>
    public Func<Rect, Rect>? PlacementProvider { get; set; }

    /// <summary>由窗口层在创建时注入依赖与桌面可用区域。</summary>
    internal void Initialize(BigFolderModel folder, ShellIconService icons, Rect workArea)
    {
        if (_folder is not null)
        {
            _folder.PropertyChanged -= OnFolderPropertyChanged;
            _folder.Items.CollectionChanged -= OnItemsCollectionChanged;
        }

        _folder = folder;
        _icons = icons;
        _workArea = workArea;
        DataContext = folder;
        folder.PropertyChanged += OnFolderPropertyChanged;
        folder.Items.CollectionChanged += OnItemsCollectionChanged;
        Rebuild();
    }

    private void OnFolderPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_folder is null || _rebuilding) return;
        if (e.PropertyName is nameof(BigFolderModel.Rows) or nameof(BigFolderModel.Columns)
            or nameof(BigFolderModel.Items) or nameof(BigFolderModel.Layout)
            or nameof(BigFolderModel.ShowName) or nameof(BigFolderModel.NameFontFamily)
            or nameof(BigFolderModel.NameFontSize) or nameof(BigFolderModel.Name))
        {
            Rebuild();
        }
    }

    private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_rebuilding) Rebuild();
    }

    /// <summary>按 B1 布局重建网格。所有旧 IconTile 必须解绑，避免事件泄漏。</summary>
    public void Rebuild()
    {
        if (_folder is null || _icons is null || _rebuilding) return;
        _rebuilding = true;
        try
        {
            // 重建会隐藏名字编辑框；若此时仍在重命名，先复位状态，
            // 避免编辑框被隐藏后回车仍把过期文本写回配置。
            if (_renaming)
            {
                _renaming = false;
                _cancelRename = true;
            }
            DetachTiles();
            // 重建代表“回到模型状态”：清掉拖动过程中可能残留的临时预览。
            _previewLayout = null;
            _previewRows = 0;
            _previewColumns = 0;
            _metrics = CardMetrics.Calculate(_folder.Rows, _folder.Columns, _workArea, _folder.ShowName,
                _folder.NameFontSize, _radiusScale);
            NameText.Visibility = Visibility.Visible;
            NamePill.Visibility = Visibility.Visible;
            NameEditor.Visibility = Visibility.Collapsed;
            ApplyMetricsToVisuals();
            try
            {
                BuildGrid();
            }
            catch (Exception ex)
            {
                // 网格构建失败会让整张卡片变成“透明”（分层窗口里没有任何可见内容），
                // 光看屏幕只会以为卡片消失了。这里必须留下明确记录。
                LogService.Error($"卡片网格构建失败：{_folder?.Name}（{_tiles.Count} 个瓦片）", ex);
                throw;
            }
            UpdateSelectionVisual();
        }
        finally
        {
            _rebuilding = false;
        }
    }

    /// <summary>
    /// 把 <see cref="_metrics"/> 应用到全部可视元素（根尺寸、卡片圆角、名字最大宽度）。
    /// 重建与拖动预览共用同一段逻辑，避免两条路径的尺寸算错开。
    /// </summary>
    private void ApplyMetricsToVisuals()
    {
        if (_folder is null) return;

        Width = _metrics.WindowWidth;
        Height = _metrics.WindowHeight;
        RootGrid.Width = _metrics.WindowWidth;
        RootGrid.Height = _metrics.WindowHeight;
        CardBorder.Width = _metrics.CardWidth;
        CardBorder.Height = _metrics.CardHeight;
        CardBorder.CornerRadius = new CornerRadius(_metrics.CornerRadius);
        // 玻璃层的圆角必须与卡片完全一致，否则高光边会“错开一圈”。
        Glass.Radius = _metrics.CornerRadius;
        // 描边层与卡片同尺寸同圆角：它只负责那 1px 的边，不参与卡片内部布局。
        CardStroke.Width = _metrics.CardWidth;
        CardStroke.Height = _metrics.CardHeight;
        CardStroke.CornerRadius = new CornerRadius(_metrics.CornerRadius);
        NameRow.Visibility = _folder.ShowName ? Visibility.Visible : Visibility.Collapsed;
        NameRow.Height = _folder.ShowName ? _metrics.LabelHeight : 0;

        // F2：配置存 pt，WPF 用 DIP；统一走 NameStyle，避免两处字号换算不一致。
        var nameDips = NameStyle.ToDips(_folder.NameFontSize);
        var family = new FontFamily(_folder.NameFontFamily);
        foreach (var block in NameBlocks())
        {
            block.FontFamily = family;
            block.FontSize = nameDips;
            block.MaxWidth = Math.Max(80, _metrics.CardWidth - 30);
        }
        NameEditor.FontFamily = family;
        NameEditor.FontSize = nameDips;
        NameEditor.MaxWidth = Math.Max(120, _metrics.CardWidth - 20);

        ApplyCornerGripOffsets(_metrics.CornerRadius);
    }

    /// <summary>
    /// v1.14.1：把四个角的热区内推到可见圆角上。
    ///
    /// 卡片是 WS_EX_LAYERED 的分层窗口：**alpha=0 的像素对鼠标是穿透的**。
    /// 圆角调到 60 px 时，“距角 0–16 px”的方形区域整个落在圆角之外（完全透明），
    /// 于是角上的缩放热区根本收不到鼠标——用户反馈“圆角大了就拖不动行列”。
    /// 圆角 r 的 45° 弧点在距角 0.293r 处，把 16×16 热区的中心放到那里，
    /// 热区就整体压在可见像素上（r=60 时内推约 9.6 px），圆角多大都能拖。
    /// </summary>
    private void ApplyCornerGripOffsets(double radius)
    {
        const double gripSize = 16;
        double inset = CardMetrics.CornerGripInset(radius, gripSize);
        foreach (var grip in ResizeGrips.Children.OfType<Border>())
        {
            var tag = grip.Tag as string;
            // 只处理四个角；上/下/左/右四条边保持贴边。
            if (tag is not ("TopLeft" or "TopRight" or "BottomLeft" or "BottomRight")) continue;

            bool left = tag.Contains("Left");
            bool top = tag.Contains("Top");

            grip.Margin = new Thickness(
                left ? inset : 0,
                top ? inset : 0,
                left ? 0 : inset,
                top ? 0 : inset);
        }
    }

    /// <summary>
    /// 拖动改行列时的实时预览：立即按新行列重算度量、重排图标，并通知宿主窗口同步改大小。
    /// 只改本地渲染，不写 <see cref="BigFolderModel.Rows"/>/Columns —— 松手时才提交，
    /// 因此中途取消不会留下脏数据。
    /// </summary>
    /// <param name="rows">预览行数。</param>
    /// <param name="columns">预览列数。</param>
    /// <param name="originX">预览状态下卡片左上角的逻辑 X（拖左/上边缘时与起始值不同）。</param>
    /// <param name="originY">预览状态下卡片左上角的逻辑 Y。</param>
    public void PreviewResize(int rows, int columns, double originX, double originY)
    {
        if (_folder is null || _icons is null) return;
        // 同一档位重复调用直接忽略：拖拽事件每帧都来，没必要每帧重建网格。
        if (_previewLayout is not null && _previewRows == rows && _previewColumns == columns) return;

        // 先用旧度量记录旧位置，再换成新度量——顺序反了位移方向就会算错。
        _slideFrom = CaptureTileCenters();
        _previewRows = rows;
        _previewColumns = columns;
        _metrics = CardMetrics.Calculate(rows, columns, _workArea, _folder.ShowName, _folder.NameFontSize, _radiusScale);
        // 预览布局按当前条目数重算：格子变少时会出现缩略区，变多时缩略区消失。
        _previewLayout = GridLayoutCalculator.Calculate(rows, columns, _folder.Items.Count);

        DetachTiles();
        ApplyMetricsToVisuals();
        BuildGrid();
        _slideFrom = null;

        LayoutPreviewed?.Invoke(this, _metrics, originX, originY);
    }

    /// <summary>结束预览：清掉临时布局回到模型状态；提交失败或取消拖拽时也用它复位。</summary>
    public void EndPreview()
    {
        if (_previewLayout is null) return;
        _previewLayout = null;
        _previewRows = 0;
        _previewColumns = 0;
        Rebuild();
        LayoutPreviewEnded?.Invoke(this);
    }

    /// <summary>记录当前每个条目在图中的中心点（相对 CellGrid），供重排后的位移动画使用。</summary>
    private Dictionary<IconReference, Point> CaptureTileCenters()
    {
        var centers = new Dictionary<IconReference, Point>();
        var padding = _metrics.Padding;
        foreach (var tile in _tiles)
        {
            centers[tile.Item] = new Point(
                padding + (Grid.GetColumn(tile) + 0.5) * _metrics.CellSize,
                padding + (Grid.GetRow(tile) + 0.5) * _metrics.CellSize);
        }
        return centers;
    }

    /// <summary>
    /// 让一个图标从旧位置平滑滑到新位置：把位移差作为初始 TranslateTransform，
    /// 再用 160ms 缓动回到 0。视觉上就是“自动排列过去”，而不是瞬移。
    /// </summary>
    private static void AnimateTileSlide(UIElement element, Vector delta)
    {
        var transform = new TranslateTransform(delta.X, delta.Y);
        element.RenderTransform = transform;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(160);
        transform.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, duration) { EasingFunction = ease });
        transform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, duration) { EasingFunction = ease });
    }

    /// <summary>名字本体 + 四个描边层，统一字号/字体/最大宽度，避免只改一层。</summary>
    private IEnumerable<TextBlock> NameBlocks()
    {
        yield return NameText;
        yield return NameOutlineLeft;
        yield return NameOutlineRight;
        yield return NameOutlineTop;
        yield return NameOutlineBottom;
    }

    private void BuildGrid()
    {
        if (_folder is null) return;
        CellGrid.Children.Clear();
        CellGrid.RowDefinitions.Clear();
        CellGrid.ColumnDefinitions.Clear();
        // 拖动预览时用临时布局，其余情况一律用模型布局（B1 的唯一实现）。
        var layout = _previewLayout ?? _folder.Layout;

        for (int r = 0; r < layout.Rows; r++)
            CellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(_metrics.CellSize) });
        for (int c = 0; c < layout.Columns; c++)
            CellGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_metrics.CellSize) });
        CellGrid.Margin = new Thickness(_metrics.Padding);

        foreach (var cell in layout.Cells)
        {
            int row = cell.CellIndex / layout.Columns;
            int column = cell.CellIndex % layout.Columns;
            if (cell.Kind == GridCellKind.Large && cell.ItemIndex is int itemIndex &&
                itemIndex >= 0 && itemIndex < _folder.Items.Count)
            {
                var item = _folder.Items[itemIndex];
                EnsureIcon(item);
                var tile = new IconTile(
                    item,
                    Math.Max(32, _metrics.CellSize - _metrics.Gap),
                    _metrics.IconSize,
                    _metrics.CornerRadius)
                {
                    Margin = new Thickness(_metrics.Gap / 2),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                tile.SetNamesVisible(_showItemNames);
                tile.SetMask(_mask);
                tile.SetCanDragOut(!_locked);
                // 主题切换后重建的格子同样使用当前调色板，避免新旧图标颜色不一致。
                tile.ApplyPalette(_palette);
                tile.Activated += OnTileActivated;
                tile.ContextMenuRequested += OnTileContextMenu;
                tile.TakeOutRequested += OnTileTakeOut;
                // 需求 2：拖动排序。拖动过程上报坐标做落点高亮，松开后按落点重排。
                tile.DragMoved += OnTileDragMoved;
                tile.DragCompleted += OnTileDragCompleted;
                tile.DragCanceled += OnTileDragCanceled;
                _tiles.Add(tile);
                Grid.SetRow(tile, row);
                Grid.SetColumn(tile, column);
                CellGrid.Children.Add(tile);

                // 拖动预览重排：让该条目从旧格子平滑滑到新格子，而不是瞬移。
                if (_slideFrom is not null && _slideFrom.TryGetValue(item, out var oldCenter))
                {
                    var newCenter = new Point(
                        _metrics.Padding + (column + 0.5) * _metrics.CellSize,
                        _metrics.Padding + (row + 0.5) * _metrics.CellSize);
                    var delta = oldCenter - newCenter;
                    if (Math.Abs(delta.X) > 0.5 || Math.Abs(delta.Y) > 0.5)
                        AnimateTileSlide(tile, delta);
                }
            }
            else if (cell.Kind == GridCellKind.ThumbnailGroup)
            {
                var thumb = CreateThumbnailGroup(cell, _metrics);
                Grid.SetRow(thumb, row);
                Grid.SetColumn(thumb, column);
                CellGrid.Children.Add(thumb);
            }
            // Empty：不添加任何占位元素，保持留空（B1）。
        }

        // 落点高亮始终是 CellGrid 的最后一层：重建后 Children 被清空，必须重新挂回去。
        _dropIndicator.Visibility = Visibility.Collapsed;
        ApplyDropIndicatorStyle();
        Panel.SetZIndex(_dropIndicator, 100);
        CellGrid.Children.Add(_dropIndicator);
    }

    /// <summary>落点高亮的样式随卡片度量与强调色更新（每次重建都会重新应用）。</summary>
    private void ApplyDropIndicatorStyle()
    {
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        Brush fill = Brushes.Transparent;
        if (accent is SolidColorBrush solid)
        {
            var brush = new SolidColorBrush(Color.FromArgb(0x38, solid.Color.R, solid.Color.G, solid.Color.B));
            if (brush.CanFreeze) brush.Freeze();
            fill = brush;
        }
        _dropIndicator.Background = fill;
        _dropIndicator.BorderBrush = accent;
        _dropIndicator.BorderThickness = new Thickness(1.5);
        // 与图标瓦片同一个圆角系数，视觉上像“这个格子被让出来了”。
        _dropIndicator.CornerRadius = new CornerRadius(Math.Max(8, _metrics.CornerRadius * 0.55));
        _dropIndicator.Margin = new Thickness(_metrics.Gap / 2);
    }

    private Border CreateThumbnailGroup(GridCell cell, CardMetrics metrics)
    {
        var indices = cell.ThumbnailIndices;
        var shape = GridLayoutCalculator.ThumbnailGridShape(indices.Count);
        // v1.13.4：已经可见的条目 = 大图标区（缩略格编号之前全部）+ 缩略区显示的条目；
        // 装不下的部分只体现在提示文案里（“还有 N 个”）。
        int hiddenCount = _folder is null
            ? 0
            : Math.Max(0, _folder.Items.Count - (cell.CellIndex + indices.Count));

        // v1.14.1：小图标尺寸、外框尺寸、列宽三者由同一个函数给出。
        // 旧式把 Grid 声明成 n×pitch（2×2 时 59），却放在 56 宽的外框里，
        // 内容比外框宽 3 px，被外框按边界裁掉右侧/底部约 2 px——
        // 这就是“缩略图仍有裁切”：左、上完好，右、下被切平。
        double gap = CardMetrics.ThumbnailGap;
        var tile = GridLayoutCalculator.ThumbnailLayout(
            metrics.IconSize, shape.Rows, shape.Columns, gap, indices.Count);
        double mini = tile.Icon;
        double totalWidth = tile.Width > 0 ? tile.Width : metrics.IconSize;
        double totalHeight = tile.Height > 0 ? tile.Height : metrics.IconSize;

        var border = new Border
        {
            Tag = "ThumbnailGroup",
            // 外框 = 内容尺寸 + 1px 余量（2×2 仍是 2×26.5+3 = 56，与大图标脚位一致），
            // 盒内零溢出；额外 1px 是给抗锯齿留的边，避免圆角边缘正好压在盒边界上被裁掉半像素。
            Width = totalWidth + 2,
            Height = totalHeight + 2,
            Margin = new Thickness(0),
            // v1.13.2：**不再画框**。v1.13.0 只是把外框缩到一个图标格大小，
            // 但「1px 边框 + 半透明底 + 中间一两个小图标」在屏幕上仍是一个空占位框，
            // 跟旁边两个铺满的图标完全不是一回事（用户截图里第三个格子就是它）。
            // 缩略区现在只剩小图标本身，点它仍然展开全部。
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            // v1.13.4：容量扩到 9 后，20+ 条目的大文件夹缩略区仍放不下全部，
            // 提示里写清还剩几个，比笼统的“还有更多”更有信息量。
            ToolTip = hiddenCount > 0 ? $"还有 {hiddenCount} 个，单击展开全部" : "单击展开全部"
        };

        if (shape.Rows <= 0 || shape.Columns <= 0)
        {
            // 没有可显示的条目：不画任何格子，避免出现一整块空方框。
            border.Child = null;
            return border;
        }

        var grid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            // v1.14.1：声明尺寸 = 列/行定义之和，且**等于外框尺寸**。
            // 旧实现每列都是 pitch（图标+缝隙），n 列比可见内容多出一个末端缝隙，
            // 多出来的 3 px 必然溢出某个盒子并被裁掉。
            // 现在缝隙算在“前一列”里（最后一列只有图标），总和恰好是可见内容宽度。
            Width = totalWidth,
            Height = totalHeight
        };
        for (int c = 0; c < shape.Columns; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(c == shape.Columns - 1 ? mini : mini + gap)
            });
        for (int r = 0; r < shape.Rows; r++)
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(r == shape.Rows - 1 ? mini : mini + gap)
            });

        // v1.13.0：只为**真实存在的条目**创建视觉。
        // 旧实现固定建 4 个 IconVisual，缺图标时它会画出 ◻ 兜底符号，
        // 屏幕上就是那两三个“空心占位框”。
        for (int i = 0; i < indices.Count; i++)
        {
            int index = indices[i];
            if (index < 0 || index >= _folder!.Items.Count) continue;

            var item = _folder.Items[index];
            EnsureIcon(item);
            if (item.Icon is null) continue;

            // v1.10.0：缩略格也走同一套图标视觉（遮罩 + 必要时补主色底），
            // 否则同一个图标在缩略格里是“空心的”、在大图标格子里是实心的。
            var visual = new IconVisual(mini);
            visual.SetMask(_mask);
            visual.SetIcon(item.Icon);
            // 缝隙已经算在前一列的列宽里，这里不再加外边距——
            // 加了就会把图标挤小（mini − gap），右下角那一格也就对不齐了。
            visual.HorizontalAlignment = HorizontalAlignment.Left;
            visual.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRow(visual, i / shape.Columns);
            Grid.SetColumn(visual, i % shape.Columns);
            grid.Children.Add(visual);
        }

        border.Child = grid;
        border.MouseLeftButtonUp += (_, e) =>
        {
            ExpandRequested?.Invoke(_folder!);
            e.Handled = true;
        };
        return border;
    }

    private void EnsureIcon(IconReference item)
    {
        if (_icons is null || item.Icon is not null) return;
        var path = !string.IsNullOrWhiteSpace(item.TargetPath) ? item.TargetPath! : item.SourcePath;
        var icon = _icons.GetIcon(path, item.IconPath, item.IconIndex);
        if (icon is not null) item.Icon = icon;
    }

    private void OnTileActivated(IconReference item)
    {
        // v1.13.6：单击启动后，重命名过程中的误触更容易发生——此时用户的意图是
        // 编辑名字，单击图标只该当作“点到别处”，由改名流程自己提交/取消。
        if (_renaming) return;
        ItemActivated?.Invoke(_folder!, item);
    }
    private void OnTileContextMenu(IconReference item, Point screenPoint)
        => ItemContextMenuRequested?.Invoke(_folder!, item, screenPoint);

    /// <summary>图标在卡片外松手：交给 App 执行“取出”。锁定状态下 IconTile 不会发起拖出。</summary>
    private void OnTileTakeOut(IconReference item, Point screenPoint)
        => ItemDraggedOut?.Invoke(_folder!, item, screenPoint);

    // ---------------------------------------------------------------------
    // v1.6.0 需求 2：卡片内拖动图标排序。
    // 语义边界：落点在卡片窗口内 → 重排；落在卡片窗口外 → 仍是“取出大文件夹”（旧行为不变）。
    // ---------------------------------------------------------------------

    private void OnTileDragMoved(IconReference item, Point screenPoint)
    {
        UpdateDropIndicator(screenPoint);
        ItemDragMoved?.Invoke(_folder!, item, screenPoint);
    }

    private void OnTileDragCanceled(IconReference item)
    {
        HideDropIndicator();
        ItemDragCanceled?.Invoke(_folder!);
    }

    private void OnTileDragCompleted(IconReference item, Point screenPoint, bool insideWindow)
    {
        HideDropIndicator();
        if (_folder is null || _locked || !insideWindow) return;
        if (!TryGetCellIndex(screenPoint, out int cellIndex)) return;

        int from = _folder.Items.IndexOf(item);
        if (from < 0) return;

        var layout = _folder.Layout;
        int target = GridLayoutCalculator.DropTargetIndex(layout, cellIndex);
        if (target < 0) return;
        target = Math.Clamp(target, 0, _folder.Items.Count - 1);
        if (target == from) return;

        // Move 会触发 CollectionChanged → Rebuild（卡片按新顺序重排），
        // 编码后的顺序就是配置里的 Items 顺序，App 收到 OrderChanged 后落盘。
        _folder.Items.Move(from, target);
        _folder.NotifyItemsChanged();
        LogService.Info($"图标排序：{item.DisplayName} 由第 {from + 1} 位移到第 {target + 1} 位。");
        OrderChanged?.Invoke(_folder);
    }

    /// <summary>把屏幕坐标换算成网格单元索引；落在卡片网格之外返回 false。</summary>
    private bool TryGetCellIndex(Point screenPoint, out int cellIndex)
    {
        cellIndex = -1;
        if (_folder is null) return false;

        Point local;
        try { local = CellGrid.PointFromScreen(screenPoint); }
        catch { return false; }

        var layout = _previewLayout ?? _folder.Layout;
        double cell = Math.Max(1, _metrics.CellSize);
        int column = (int)Math.Floor(local.X / cell);
        int row = (int)Math.Floor(local.Y / cell);
        if (row < 0 || column < 0 || row >= layout.Rows || column >= layout.Columns) return false;

        cellIndex = row * layout.Columns + column;
        return true;
    }

    /// <summary>按拖动位置高亮目标格；落在卡片外则隐藏高亮。</summary>
    private void UpdateDropIndicator(Point screenPoint)
    {
        if (_folder is null || _locked || !TryGetCellIndex(screenPoint, out int cellIndex))
        {
            HideDropIndicator();
            return;
        }

        var layout = _previewLayout ?? _folder.Layout;
        Grid.SetRow(_dropIndicator, cellIndex / layout.Columns);
        Grid.SetColumn(_dropIndicator, cellIndex % layout.Columns);
        if (_dropIndicator.Parent is null) CellGrid.Children.Add(_dropIndicator);
        _dropIndicator.Visibility = Visibility.Visible;
    }

    private void HideDropIndicator() => _dropIndicator.Visibility = Visibility.Collapsed;

    private void DetachTiles()
    {
        foreach (var tile in _tiles)
        {
            tile.Activated -= OnTileActivated;
            tile.ContextMenuRequested -= OnTileContextMenu;
            tile.TakeOutRequested -= OnTileTakeOut;
            tile.DragMoved -= OnTileDragMoved;
            tile.DragCompleted -= OnTileDragCompleted;
            tile.DragCanceled -= OnTileDragCanceled;
            tile.Detach();
        }
        _tiles.Clear();
    }

    /// <summary>设置选中态；由 App 统一保证同一时间只有一个文件夹名字被选中。</summary>
    public void SetNameSelected(bool selected)
    {
        if (_folder is null) return;
        _folder.IsNameSelected = selected;
        UpdateSelectionVisual();
    }

    private void UpdateSelectionVisual()
    {
        if (_folder is null) return;
        // 注意：这里不再用 SelectionBrush 填充名字胶囊。
        // 1.1.0 中“名字有一层半透明背景”的根因是：新建文件夹会自动 SelectName，
        // 而 UpdateSelectionVisual 把选中态画成 NamePill.Background；其他旧卡片没有选中，
        // 所以只有最新新建的那一张带背景。现在选中态只保留卡片描边，名字背景只由
        // 托盘的“文字黑色背景”设置控制（默认 0=完全透明）。
        ApplyNameBackground();

        // v1.6.0：描边优先取宿主下发的调色板，而不是每次去 Application.Resources 现查。
        // 卡片跑在独立 HwndSource 里，资源变更不会广播过来；统一走调色板可以保证
        // “切换主题后旧卡片与新卡片的描边完全一致”，不会再出现旧卡片留着上一套描边的情况。
        var border = _palette?.Border ?? (Brush)Application.Current.Resources["CardBorderBrush"];
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        // 描边画在 CardStroke 上（卡片本体 BorderThickness 恒为 0）。
        CardStroke.BorderBrush = _dragHighlight || _folder.IsNameSelected ? accent : border;
    }

    /// <summary>
    /// 名字胶囊背景：默认完全透明；托盘滑块 &gt; 0 时使用黑色 + 指定 alpha。
    /// 只覆盖名字文字区域，不扩展到卡片内容。
    /// </summary>
    private void ApplyNameBackground()
    {
        if (_nameBackgroundOpacity <= 0.001)
        {
            NamePill.Background = Brushes.Transparent;
            return;
        }

        byte alpha = (byte)Math.Round(Math.Clamp(_nameBackgroundOpacity, 0, 1) * 255);
        var brush = new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));
        if (brush.CanFreeze) brush.Freeze();
        NamePill.Background = brush;
    }

    /// <summary>锁定后移除边缘缩放热区和移动光标；仍保留图标双击/展开查看。</summary>
    private void ApplyLockVisual()
    {
        ResizeGrips.IsHitTestVisible = !_locked;
        CardBorder.Cursor = _locked ? Cursors.Arrow : Cursors.SizeAll;
        if (_locked)
        {
            _movePressed = false;
            _moving = false;
            if (Mouse.Captured == CardBorder) CardBorder.ReleaseMouseCapture();
            Mouse.OverrideCursor = null;
        }
    }

    private void OnNameMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_folder is null || _renaming) return;
        e.Handled = true;
        Focus();
        Keyboard.Focus(this);

        if (_folder.IsNameSelected)
        {
            BeginRename();
            return;
        }

        SetNameSelected(true);
        SelectionChanged?.Invoke(_folder);
    }

    public void BeginRename()
    {
        if (_folder is null || !_folder.ShowName || _renaming || _locked) return;
        _renaming = true;
        _cancelRename = false;
        NameEditor.Text = _folder.Name;
        NameEditor.Visibility = Visibility.Visible;
        NameText.Visibility = Visibility.Collapsed;
        NamePill.Visibility = Visibility.Collapsed;
        NameEditor.Focus();
        NameEditor.SelectAll();
        Keyboard.Focus(NameEditor);
    }

    /// <summary>
    /// 修复 3：卡片失活/焦点外移时提交内联重命名。
    /// 由 BigFolderWindow 在 WM_ACTIVATE(WA_INACTIVE) 与本控件的
    /// IsKeyboardFocusWithinChanged 两处调用，保证编辑框不会滞留。
    /// </summary>
    public void CommitRenameIfEditing()
    {
        if (_renaming) CommitRename();
    }

    private void CommitRename()
    {
        if (!_renaming || _folder is null) return;
        _renaming = false;        var value = NameEditor.Text.Trim();
        if (!_cancelRename && value.Length > 0)
        {
            _folder.Name = value.Length > 60 ? value[..60] : value;
            FolderChanged?.Invoke(_folder);
        }
        NameEditor.Visibility = Visibility.Collapsed;
        NameText.Visibility = Visibility.Visible;
        NamePill.Visibility = Visibility.Visible;
        _cancelRename = false;
        Rebuild();
    }

    private void OnNameEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitRename();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _cancelRename = true;
            CommitRename();
            e.Handled = true;
        }
    }

    private void OnNameEditorLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_renaming) CommitRename();
    }

    /// <summary>
    /// 功能 8：单击卡片后按 Delete 删除大文件夹。
    /// 只删除“视图/引用”，不删除桌面或磁盘原文件；App 仍会弹确认框。
    /// 锁定状态下忽略，避免误删。
    /// </summary>
    private void OnCardPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || _folder is null || _renaming) return;
        if (_locked)
        {
            LogService.Info("已锁定大文件夹，忽略 Delete 删除请求。");
            e.Handled = true;
            return;
        }
        DeleteRequested?.Invoke(_folder);
        e.Handled = true;
    }

    private void OnCardContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (_folder is null) return;
        // 图标自己的右键菜单已处理，不重复弹出卡片菜单。
        if (e.OriginalSource is DependencyObject source && FindAncestor<IconTile>(source) is not null)
            return;
        e.Handled = true;
        CardContextMenuRequested?.Invoke(_folder);
    }

    /// <summary>节点是否位于“文件夹名字”区域内（名字本体、描边层、名字胶囊都算）。</summary>
    private bool IsWithinNameRow(DependencyObject? node)
    {
        while (node is not null)
        {
            if (ReferenceEquals(node, NameRow)) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T found) return found;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }

    private void OnCardDragOver(object sender, DragEventArgs e)
    {
        if (_locked || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        e.Effects = DragDropEffects.Copy;
        SetDragHighlight(true);
        e.Handled = true;
    }

    private void OnCardDragLeave(object sender, DragEventArgs e) => SetDragHighlight(false);

    private void OnCardDrop(object sender, DragEventArgs e)
    {
        SetDragHighlight(false);
        if (_locked)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            FilesDropped?.Invoke(files);
            e.Handled = true;
        }
    }

    /// <summary>原生 IDropTarget 与 WPF 回退路径共用的拖入高亮；不改变选中态。</summary>
    public void SetDragHighlight(bool highlight)
    {
        if (_dragHighlight == highlight) return;
        _dragHighlight = highlight;
        UpdateSelectionVisual();
    }

    /// <summary>原生 IDropTarget 读到 CF_HDROP 后把路径交给 App；路径仍会在 App 层校验。</summary>
    public void RaiseFilesDropped(string[] files)
    {
        if (_locked) return;
        if (files.Length > 0) FilesDropped?.Invoke(files);
    }

    // ---------------------------------------------------------------------
    // N1：卡片内部空白拖动移动 + 吸附参考线。
    // 与 C1 的边界：距卡片边缘 <=8px 一律交给 ResizeGrips；图标/缩略区/名字不启动移动。
    // ---------------------------------------------------------------------

    private void OnCardMoveDown(object sender, MouseButtonEventArgs e)
    {
        if (_folder is null || _renaming || _locked || e.ChangedButton != MouseButton.Left || e.ClickCount > 1) return;
        if (e.OriginalSource is not DependencyObject source) return;
        if (FindAncestor<IconTile>(source) is not null) return;
        if (FindAncestor<Border>(source) is Border border &&
            (ResizeGrips.Children.Contains(border) || string.Equals(border.Tag as string, "ThumbnailGroup", StringComparison.Ordinal)))
            return;

        var point = e.GetPosition(CardBorder);
        if (IsInResizeZone(point)) return;

        // 功能 8：先让卡片拿到键盘焦点，随后 Delete 才能通过 PreviewKeyDown 到达。
        Focus();
        Keyboard.Focus(this);
        _movePressed = true;
        _moving = false;
        _pressOnName = IsWithinNameRow(source);
        _movePressPoint = point;
        _moveStartScreen = PointToScreen(e.GetPosition(this));
        _moveStartX = _folder.X;
        _moveStartY = _folder.Y;
        SetGlassPress(true);
    }

    private void OnCardMoveMove(object sender, MouseEventArgs e)
    {
        if (!_movePressed || _folder is null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndMoveDrag(commit: false);
            return;
        }

        var currentScreen = PointToScreen(e.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        double dx = (currentScreen.X - _moveStartScreen.X) / Math.Max(0.1, dpi.DpiScaleX);
        double dy = (currentScreen.Y - _moveStartScreen.Y) / Math.Max(0.1, dpi.DpiScaleY);

        if (!_moving)
        {
            var current = e.GetPosition(CardBorder);
            if (Math.Abs(current.X - _movePressPoint.X) < 4 && Math.Abs(current.Y - _movePressPoint.Y) < 4)
                return;
            _moving = true;
            CardBorder.CaptureMouse();
            Mouse.OverrideCursor = Cursors.SizeAll;
        }

        // 吸附以“卡片可见矩形”为准，而不是包含 6px 透明边缘的窗口矩形。
        var cardRect = new Rect(
            _moveStartX + CardMetrics.WindowMargin + dx,
            _moveStartY + CardMetrics.WindowMargin + dy,
            _metrics.CardWidth,
            _metrics.CardHeight);
        bool disableSnap = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        var snap = SnapProvider?.Invoke(cardRect, disableSnap);

        // 先得到候选位置（吸附优先），再交给互斥约束：卡片之间不允许重叠。
        // 两者顺序不能反——否则吸附会把卡片又拉回邻居身上。
        double candidateX = snap is not null ? snap.X - CardMetrics.WindowMargin : _moveStartX + dx;
        double candidateY = snap is not null ? snap.Y - CardMetrics.WindowMargin : _moveStartY + dy;
        var windowRect = new Rect(candidateX, candidateY, _metrics.WindowWidth, _metrics.WindowHeight);
        var placed = PlacementProvider?.Invoke(windowRect) ?? windowRect;

        _folder.X = placed.X;
        _folder.Y = placed.Y;

        // 被邻居推开后，吸附边已经不再贴合，参考线要隐藏，避免“有线但卡片没贴上去”。
        bool deflected = Math.Abs(placed.X - candidateX) > 0.5 || Math.Abs(placed.Y - candidateY) > 0.5;
        GuidesChanged?.Invoke(
            deflected ? null : snap?.VerticalGuide,
            deflected ? null : snap?.HorizontalGuide);
        e.Handled = true;
    }

    private void OnCardMoveUp(object sender, MouseButtonEventArgs e)
    {
        if (!_movePressed) return;
        // v1.7.0：卡片空白处的“纯单击”（没有移动过）直接展开全屏视图。
        // 参考视频里就是“点一下大文件夹 → 进入文件夹”，而旧实现只有缩略区那一格能展开，
        // 条目少于一整页时（没有缩略区）根本没有展开入口。
        bool clicked = !_moving && !_pressOnName;
        EndMoveDrag(commit: _moving);
        if (clicked && _folder is not null) ExpandRequested?.Invoke(_folder);
        e.Handled = true;
    }

    private void OnCardMoveLostCapture(object sender, MouseEventArgs e)
    {
        if (_moving || _movePressed) EndMoveDrag(commit: _moving);
    }

    private void EndMoveDrag(bool commit)
    {
        bool wasMoving = _moving;
        _movePressed = false;
        SetGlassPress(false);
        _moving = false;
        _pressOnName = false;
        if (Mouse.Captured == CardBorder) CardBorder.ReleaseMouseCapture();
        Mouse.OverrideCursor = null;
        GuidesChanged?.Invoke(null, null);
        if (commit && wasMoving && _folder is not null)
        {
            MoveCommitted?.Invoke(_folder, _folder.X, _folder.Y);
            FolderChanged?.Invoke(_folder);
        }
    }

    /// <summary>点是否落在 8px 边缘/角点缩放热区；是则让 C1 处理，不启动 N1 移动。</summary>
    private bool IsInResizeZone(Point point)
    {
        const double edge = 8;
        double w = Math.Max(0, CardBorder.ActualWidth);
        double h = Math.Max(0, CardBorder.ActualHeight);
        return point.X <= edge || point.Y <= edge || point.X >= w - edge || point.Y >= h - edge;
    }

    private void OnResizeGripDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border grip || _folder is null || _locked || e.ChangedButton != MouseButton.Left) return;
        _resizeGrip = grip;
        _resizeDirection = grip.Tag as string ?? string.Empty;
        _resizeStartScreen = PointToScreen(e.GetPosition(this));
        _resizeStartRows = _folder.Rows;
        _resizeStartColumns = _folder.Columns;
        _resizeStartX = _folder.X;
        _resizeStartY = _folder.Y;
        // 锚定起始步长与度量：预览期间 _metrics 会被替换，档位推导不能再读它。
        _resizeStartCellSize = _metrics.CellSize;
        _resizeStartMetrics = _metrics;
        _resizing = true;
        grip.CaptureMouse();
        ResizeHint.Visibility = Visibility.Visible;
        ResizeHintText.Text = $"{_folder.Rows} × {_folder.Columns}";
        e.Handled = true;
    }

    private void OnResizeGripMove(object sender, MouseEventArgs e)
    {
        if (!_resizing || _folder is null || e.LeftButton != MouseButtonState.Pressed) return;
        var current = PointToScreen(e.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        double dx = (current.X - _resizeStartScreen.X) / Math.Max(0.1, dpi.DpiScaleX);
        double dy = (current.Y - _resizeStartScreen.Y) / Math.Max(0.1, dpi.DpiScaleY);

        bool horizontal = _resizeDirection.Contains("Left") || _resizeDirection.Contains("Right");
        bool vertical = _resizeDirection.Contains("Top") || _resizeDirection.Contains("Bottom");
        if (_resizeDirection.Contains("Left")) dx = -dx;
        if (_resizeDirection.Contains("Top")) dy = -dy;

        var (rows, cols) = GridLayoutCalculator.DeriveSize(
            _resizeStartRows, _resizeStartColumns, dx, dy, _resizeStartCellSize, horizontal, vertical);
        ResizeHintText.Text = $"{rows} × {cols}";

        // 实时预览：拖动过程中就按新行列重排并改窗口大小，松手只是确认。
        // 拖左/上边缘时卡片左上角要反向平移，否则会变成“从右下角长出来”。
        var previewMetrics = CardMetrics.Calculate(rows, cols, _workArea, _folder.ShowName, _folder.NameFontSize, _radiusScale);
        double previewX = _resizeDirection.Contains("Left")
            ? _resizeStartX + _resizeStartMetrics.CardWidth - previewMetrics.CardWidth
            : _resizeStartX;
        double previewY = _resizeDirection.Contains("Top")
            ? _resizeStartY + _resizeStartMetrics.CardHeight - previewMetrics.CardHeight
            : _resizeStartY;
        PreviewResize(rows, cols, previewX, previewY);

        e.Handled = true;
    }

    private void OnResizeGripUp(object sender, MouseButtonEventArgs e)
    {
        if (!_resizing || _folder is null) return;
        _resizing = false;
        if (_resizeGrip is not null)
        {
            _resizeGrip.ReleaseMouseCapture();
            _resizeGrip = null;
        }
        ResizeHint.Visibility = Visibility.Collapsed;

        var hint = ResizeHintText.Text.Split('×');
        if (hint.Length != 2 || !int.TryParse(hint[0].Trim(), out _) || !int.TryParse(hint[1].Trim(), out _))
        {
            e.Handled = true;
            return;
        }

        // 预览过程中已经算好行列，这里直接取用：再推导一次反而可能与用户看到的预览不一致。
        int rows = _previewRows > 0 ? _previewRows : _resizeStartRows;
        int cols = _previewColumns > 0 ? _previewColumns : _resizeStartColumns;

        if (rows != _resizeStartRows || cols != _resizeStartColumns)
        {
            var newMetrics = CardMetrics.Calculate(rows, cols, _workArea, _folder.ShowName, _folder.NameFontSize, _radiusScale);
            double newX = _resizeDirection.Contains("Left")
                ? _resizeStartX + _resizeStartMetrics.CardWidth - newMetrics.CardWidth
                : _resizeStartX;
            double newY = _resizeDirection.Contains("Top")
                ? _resizeStartY + _resizeStartMetrics.CardHeight - newMetrics.CardHeight
                : _resizeStartY;

            // 先清掉临时布局再提交：App 改模型会触发 Rebuild，届时以真实行列为准。
            _previewLayout = null;
            _previewRows = 0;
            _previewColumns = 0;
            ResizeCommitted?.Invoke(_folder, rows, cols, newX, newY);
            // 通知宿主窗口清掉预览位置，改按模型坐标定位（模型的 Rows/Columns 已被 App 更新）。
            LayoutPreviewEnded?.Invoke(this);
        }
        else
        {
            // 行列没变：退出预览、恢复模型尺寸（EndPreview 内部会通知宿主窗口）。
            EndPreview();
        }

        e.Handled = true;
    }

    /// <summary>窗口销毁时调用，解除全部模型/集合事件。</summary>
    public void Detach()
    {
        DetachTiles();
        if (_folder is not null)
        {
            _folder.PropertyChanged -= OnFolderPropertyChanged;
            _folder.Items.CollectionChanged -= OnItemsCollectionChanged;
        }
        ItemActivated = null;
        ItemContextMenuRequested = null;
        ExpandRequested = null;
        CardContextMenuRequested = null;
        SelectionChanged = null;
        FolderChanged = null;
        ResizeCommitted = null;
        FilesDropped = null;
        MoveCommitted = null;
        GuidesChanged = null;
        DeleteRequested = null;
        ItemDraggedOut = null;
        OrderChanged = null;
        LayoutPreviewed = null;
        LayoutPreviewEnded = null;
        SnapProvider = null;
        PlacementProvider = null;
        CardBorder.PreviewMouseLeftButtonDown -= OnCardMoveDown;
        CardBorder.PreviewMouseMove -= OnCardMoveMove;
        CardBorder.PreviewMouseLeftButtonUp -= OnCardMoveUp;
        CardBorder.LostMouseCapture -= OnCardMoveLostCapture;
    }
}
