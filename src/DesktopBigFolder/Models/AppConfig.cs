// 文件：src\DesktopBigFolder\Models\AppConfig.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;

namespace DesktopBigFolder.Models;

/// <summary>
/// 大文件夹卡片的底色主题（v1.9.0：四种）。
///
/// 只影响卡片底色与文字色，不改变圆角、网格骨架、缩略区和名字位置。
/// 取值 0/1 与 v1.8 的 White/Black 对齐，旧配置不需要额外映射。
/// </summary>
public enum CardTheme
{
    /// <summary>浅色：白色半透明磨砂卡片（旧称“白色”）。</summary>
    Light = 0,

    /// <summary>深色：深灰半透明磨砂卡片（旧称“黑色”）。</summary>
    Dark = 1,

    /// <summary>跟随系统：与 Windows“应用模式”的浅色/深色保持一致。</summary>
    System = 2,

    /// <summary>
    /// 自动壁纸取色：解码当前壁纸、取平均色，按亮度决定浅底还是深底，
    /// 并把卡片底色染向该色相——卡片像从壁纸上“长出来”的。
    /// </summary>
    Wallpaper = 3
}

/// <summary>
/// v1.18.0：大文件夹的表面形式（与「配色主题」正交）。
///
/// 为什么把“形式”从 <see cref="CardTheme"/> 里拆出来：
/// <see cref="CardTheme"/> 决定的是**颜色**（浅/深/跟随系统/壁纸取色），
/// 而这里决定的是**表面材质**——纯色、静态壁纸模糊、实时动态模糊。
/// 两者任意组合都成立（例如“深色 + 实时模糊”“浅色 + 纯色”），
/// 混在一个枚举里会变成 4×3=12 个组合，菜单也放不下。
/// </summary>
public enum CardStyle
{
    /// <summary>
    /// 纯色卡片：只铺一层带透明度的底色，不画任何模糊。
    /// 透明度由 <see cref="AppConfig.CardOpacity"/> 控制，文字与图标始终不透明。
    /// </summary>
    Solid = 0,

    /// <summary>
    /// 静态背景模糊：把壁纸缩到 1/8 做两次高斯，卡片按自身位置取一块放大。
    /// 成本固定为“一张小图”，与卡片数量无关；只有换壁纸时才重建。
    /// </summary>
    StaticBlur = 1,

    /// <summary>
    /// 实时动态背景模糊：后台线程持续抓取屏幕合成画面、模糊后逐卡刷新。
    /// 默认关闭；开启后卡片背后的一切（含动态壁纸、视频）都会实时被模糊。
    /// 与 <see cref="StaticBlur"/> 互斥——同一时刻只有一种生效。
    /// </summary>
    LiveBlur = 2
}

/// <summary>
/// 单条大文件夹条目的收纳方式（v4 引入）。
/// </summary>
public enum ItemStorage
{
    /// <summary>
    /// 纯引用：文件留在原处，只登记绝对路径。
    /// 用于非桌面目录的条目，以及无法移动（跨卷、公共桌面无权限）时退化的场景。
    /// </summary>
    Reference = 0,

    /// <summary>
    /// 保管库：文件已真实移入 %LOCALAPPDATA%\DesktopBigFolder\Vault，
    /// 桌面因此必然看不到它，不依赖资源管理器的“显示隐藏文件”开关。
    /// 拖出、移除、退出程序时移回原桌面路径。
    /// </summary>
    Vault = 1
}

/// <summary>
/// v1.15.3（schema 10）：整体存储模型的迁移状态。
///
/// 逐张卡片的实际目录记在 <see cref="BigFolderModel.BackendDirectory"/>，
/// 这里只记录「全局是否已完成到 InPlace 的迁移」，用于：
///  - 迁移脚本/命令判断能否再迁（已完成后不再重复扫描）；
///  - 排障时一眼看出当前配置处于哪一代模型；
///  - 未来若需要回滚，据此决定是否把条目搬回 Vault。
/// </summary>
public enum StorageModel
{
    /// <summary>旧模型：条目在 %LOCALAPPDATA%\...\Vault\&lt;folderId&gt;，退出还原、启动重收。</summary>
    Vault = 0,

    /// <summary>新模型：条目住在桌面上的同名真实文件夹里，零会话搬移、零复制。</summary>
    InPlace = 1
}

/// <summary>
/// v1.8.0：全局外观参数的取值范围与钳制规则。
/// 托盘滑块、配置校验、布局计算共用同一份常量，避免三处各写一套数字。
/// </summary>
public static class AppearanceLimits
{
    /// <summary>展开背景模糊半径下限（DIP）：0 = 不模糊，直接显示壁纸。</summary>
    public const double MinPanelBlurRadius = 0;

    /// <summary>展开背景模糊半径上限（DIP）。</summary>
    public const double MaxPanelBlurRadius = 30;

    /// <summary>默认模糊半径：能明显看出“壁纸被糊掉”，又不至于糊成一团色块。</summary>
    public const double DefaultPanelBlurRadius = 16;

    /// <summary>圆角缩放系数下限：0 = 直角。</summary>
    public const double MinCornerRadiusScale = 0;

    /// <summary>圆角缩放系数上限：1 = 标准圆角。</summary>
    public const double MaxCornerRadiusScale = 1;

    /// <summary>v1.18.0：纯色卡片底色的不透明度下限（0 = 完全透明，能看见背后的桌面）。</summary>
    public const double MinCardOpacity = 0;

    /// <summary>v1.18.0：纯色卡片底色的不透明度上限（1 = 完全不透明）。</summary>
    public const double MaxCardOpacity = 1;

    /// <summary>
    /// v1.18.0：默认不透明度 0.92。
    /// 与 v1.17.0 纯色底色的固定 alpha 0xE8（232/255≈0.91）基本一致，
    /// 老用户升级后观感不会突然变化。
    /// </summary>
    public const double DefaultCardOpacity = 0.92;

    /// <summary>v1.18.0：实时模糊的默认帧率上限。模糊后的画面看不出高帧率差异，24fps 足够且省电。</summary>
    public const int DefaultLiveBlurFps = 24;

    /// <summary>v1.18.0：实时模糊帧率下限与上限（托盘不直接暴露，仅作钳制）。</summary>
    public const int MinLiveBlurFps = 10;
    public const int MaxLiveBlurFps = 60;

    /// <summary>v1.18.0：不透明度钳制；非有限值退回默认值。</summary>
    public static double ClampCardOpacity(double value)
        => double.IsFinite(value) ? Math.Clamp(value, MinCardOpacity, MaxCardOpacity) : DefaultCardOpacity;

    /// <summary>v1.18.0：实时模糊帧率钳制；非有限值退回默认值。</summary>
    public static int ClampLiveBlurFps(int value)
        => Math.Clamp(value <= 0 ? DefaultLiveBlurFps : value, MinLiveBlurFps, MaxLiveBlurFps);

    /// <summary>模糊半径钳制；非有限值（NaN/∞）退回默认值。</summary>
    public static double ClampBlurRadius(double value)
        => double.IsFinite(value) ? Math.Clamp(value, MinPanelBlurRadius, MaxPanelBlurRadius) : DefaultPanelBlurRadius;

    /// <summary>圆角缩放钳制；非有限值退回 1（标准圆角）。</summary>
    public static double ClampCornerScale(double value)
        => double.IsFinite(value) ? Math.Clamp(value, MinCornerRadiusScale, MaxCornerRadiusScale) : MaxCornerRadiusScale;

    /// <summary>
    /// 标准圆角（圆角滑块的最大值）。v1.9.0 起只有一套“大文件夹”主题，
    /// 固定为 60 DIP——沿用 v1.7 参考视频里那块容器的圆润观感。
    /// </summary>
    public static double StandardCornerRadius => CardMetrics.StandardCornerRadius;
}

/// <summary>
/// 配置根对象。只保存引用索引与外观设置，不保存任何文件内容。
/// 序列化由 <see cref="Services.ConfigService"/> 负责，UI 不直接读写磁盘。
/// </summary>
public sealed class AppConfig
{
    /// <summary>
    /// 配置结构版本。
    /// v2：主题、阴影、字号上限 30pt；
    /// v3：图标名字、锁定、名字黑色背景透明度、桌面图标隐藏状态；
    /// v4：收纳方式（引用 / 保管库）、原始桌面路径、保管库相对路径；
    /// v5：展开背景模糊半径、任务栏模糊开关、圆角缩放；
    /// v6：背景改为整屏一次模糊，任务栏模糊默认关闭（见 <see cref="BlurTaskbar"/>）；
    /// v7：移除卡片皮肤、主题扩为四种、新增卡片背景模糊与图标遮罩；
    /// v8：背景改为读取桌面壁纸层像素（兼容幻灯片与动态壁纸），新增“跟随动态壁纸”开关；
    /// v9：彻底移除“大文件夹背景”高斯模糊及其实时刷新链路（旧配置里的对应字段被忽略）；
    /// v10：新增 <see cref="StorageMode"/>，条目从保管库迁到桌面同名真实文件夹（InPlace）；
    /// v11：移除“连任务栏一起模糊”（展开背景改为纯全屏壁纸模糊，始终覆盖任务栏），
    ///      模糊半径改为同时作用于卡片与展开背景，新增 <see cref="DisableAnimations"/>。
    /// v12：表面形式与配色主题拆开（新增 <see cref="CardStyle"/>），
    ///      新增 <see cref="CardOpacity"/> 与 <see cref="LiveBlurFps"/>，新增实时动态背景模糊。
    /// v13：新增壁纸放置校准缓存（<see cref="WallpaperOffsetX"/> / <see cref="WallpaperOffsetY"/> /
    ///      <see cref="WallpaperOffsetStamp"/>），让卡片玻璃瓦片与展开背景共用同一份偏移。
    /// </summary>
    public int SchemaVersion { get; set; } = 13;

    /// <summary>
    /// v1.19.0：壁纸放置校准的水平 / 垂直偏移（DIP）。
    ///
    /// Windows 的“填充”并非严格居中裁切，超宽屏 + 16:9 壁纸这类组合下会有固定平移
    /// （本机实测竖直约 82px）。这个偏移由“抓真实桌面 + 分块配准”算出，缓存下来，
    /// 启动时直接使用，避免每次开程序重新校准。
    /// </summary>
    public double WallpaperOffsetX { get; set; }

    /// <inheritdoc cref="WallpaperOffsetX"/>
    public double WallpaperOffsetY { get; set; }

    /// <summary>
    /// v1.19.0：偏移对应的校准指纹（壁纸文件 + Windows 壁纸样式 + 屏幕几何）。
    /// 与当前环境不符时视为缓存失效，需要重新校准。
    /// </summary>
    public string WallpaperOffsetStamp { get; set; } = string.Empty;

    /// <summary>
    /// v1.15.3：存储模型。默认 <see cref="StorageModel.Vault"/>，
    /// 逐张迁移完成后由迁移流程置为 <see cref="StorageModel.InPlace"/>。
    /// 旧版本读到未知枚举值会忽略该字段，仍按各条目的路径正常处理，不会丢文件。
    /// </summary>
    public StorageModel StorageMode { get; set; } = StorageModel.Vault;

    /// <summary>是否显示所有大文件夹名字（托盘全局开关）。</summary>
    public bool ShowNames { get; set; } = true;

    /// <summary>
    /// 是否在大文件夹内部显示每个图标的名字（托盘全局开关）。
    /// 默认 false，保持 1.1.0 的“只有图标、名字见工具提示”视觉，避免升级后格子突然变拥挤。
    /// </summary>
    public bool ShowItemNames { get; set; }

    /// <summary>
    /// 是否锁定所有大文件夹。锁定后禁止移动、缩放、重命名、删除、拖入/拖出和移除条目；
    /// 仍允许打开图标和展开查看。该开关只影响视图，不改动原文件。
    /// </summary>
    public bool Locked { get; set; }

    /// <summary>
    /// 大文件夹名字的黑色背景不透明度，0.0–1.0，0 表示完全透明。
    /// 托盘使用 0–100 的连续滑块调节，不设固定档位，满足“无级调节”。
    /// </summary>
    public double NameBackgroundOpacity { get; set; }

    /// <summary>全局名字字号（pt），新增文件夹的默认值。</summary>
    public double NameFontSize { get; set; } = NameStyle.DefaultFontSize;

    /// <summary>全局名字字体，新增文件夹的默认值。</summary>
    public string NameFontFamily { get; set; } = "Segoe UI Variable Text";

    /// <summary>全局卡片底色主题（v1.9.0：浅色 / 深色 / 跟随系统 / 自动壁纸取色）。</summary>
    public CardTheme CardTheme { get; set; } = CardTheme.Light;

    /// <summary>
    /// v1.18.0：表面形式（纯色 / 静态模糊 / 实时模糊）。与 <see cref="CardTheme"/> 正交。
    /// 默认 <see cref="CardStyle.StaticBlur"/>，与 v1.17.0 的“玻璃 + 壁纸模糊”观感一致。
    /// </summary>
    public CardStyle CardStyle { get; set; } = CardStyle.StaticBlur;

    /// <summary>
    /// v1.18.0：纯色卡片底色的不透明度（0–1）。只影响底色，文字/图标/描边不受影响。
    /// 仅当 <see cref="CardStyle"/> = <see cref="CardStyle.Solid"/> 时有意义；
    /// 模糊形态的浓淡由 <see cref="PanelBlurRadius"/> 的玻璃 tint 决定。
    /// </summary>
    public double CardOpacity { get; set; } = AppearanceLimits.DefaultCardOpacity;

    /// <summary>
    /// v1.18.0：实时动态模糊的帧率上限（10–60）。模糊后的画面看不出帧率差异，
    /// 默认 24fps：既跟得上动态壁纸，又把 CPU 占用压在可接受范围。
    /// </summary>
    public int LiveBlurFps { get; set; } = AppearanceLimits.DefaultLiveBlurFps;

    /// <summary>是否绘制卡片柔和阴影（N3），托盘菜单可即时开关。</summary>
    public bool ShowShadow { get; set; } = true;

    /// <summary>
    /// v1.9.0：图标遮罩形状。None = 保留图标原始轮廓（默认）；
    /// 其余五种把图标裁成统一形状，卡片与展开视图同时生效。
    /// </summary>
    public IconMask IconMask { get; set; } = IconMask.None;

    /// <summary>
    /// v1.8.0：模糊数值（DIP，0–30，整数）。
    ///
    /// v1.17.0 起同时作用于两处：**大文件夹卡片的磨砂程度**与**展开背景的模糊程度**；
    /// 0 = 关闭模糊——卡片退成纯色调玻璃（不铺壁纸），展开背景显示清晰壁纸。
    /// 字段名沿用旧名，避免老配置里的数值丢失（JSON 键不变）。
    /// </summary>
    public double PanelBlurRadius { get; set; } = AppearanceLimits.DefaultPanelBlurRadius;

    /// <summary>
    /// v1.17.0：关闭所有动效。开启后图标重排、展开/收起、翻页都直接落位，
    /// 不播任何过渡；拖动时的幽灵图标跟随属于拖拽反馈，不受此开关影响。
    /// </summary>
    public bool DisableAnimations { get; set; }

    /// <summary>
    /// v1.8.0：卡片圆角缩放系数 0–1。1 = 标准圆角（60 DIP），0 = 直角。
    /// 全局生效，托盘滑块按标准圆角换算成像素显示。
    /// </summary>
    public double CornerRadiusScale { get; set; } = AppearanceLimits.MaxCornerRadiusScale;

    /// <summary>所有大文件夹。顺序即桌面上的创建顺序，不依赖桌面图标序号。</summary>
    public List<BigFolderModel> Folders { get; set; } = new();

    /// <summary>是否允许随 Windows 启动（由安装器和托盘开关维护）。</summary>
    public bool StartWithWindows { get; set; } = true;

    /// <summary>
    /// v1.13.0：手动启动时是否在托盘上方弹出“已启动”提示。
    /// 只对“双击 exe”这种手动启动有效；开机自启与安装器的注册调用一律静默。
    /// 默认开——托盘程序双击后没有任何可见窗口，不提示的话用户会以为没启动成功。
    /// </summary>
    public bool ShowLaunchToast { get; set; } = true;
}

/// <summary>
/// 一个大文件夹的配置与运行时状态。
/// 图标顺序就是 B1 的“行优先编号”顺序：Items[0] 为 1 号，依此类推。
/// </summary>
public sealed class BigFolderModel : INotifyPropertyChanged
{
    private string _name = "未命名";
    private int _rows = 3;
    private int _columns = 3;
    private double _x = 80;
    private double _y = 80;
    private bool _showName = true;
    private double _nameFontSize = NameStyle.DefaultFontSize;
    private string _nameFontFamily = "Segoe UI Variable Text";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// v1.15.0：InPlace 后端目录（桌面上的真实文件夹）。
    /// 为空 = 沿用保管库（Vault）模型；非空 = 条目直接住在这个目录里，
    /// 退出时不还原、启动时不重收，只隐藏这一个目录图标。
    /// 旧版本会忽略该字段；因为条目的 VaultRelativePath 是绝对路径，
    /// 旧版仍能正确还原，降级不会丢文件。
    /// </summary>
    public string? BackendDirectory { get; set; }

    public string Name
    {
        get => _name;
        set => SetField(ref _name, string.IsNullOrWhiteSpace(value) ? "未命名" : value.Trim());
    }

    /// <summary>行数，允许 1..6。</summary>
    public int Rows
    {
        get => _rows;
        set
        {
            var v = Math.Clamp(value, 1, 6);
            SetField(ref _rows, v);
            RaiseLayoutChanged();
        }
    }

    /// <summary>列数，允许 1..6；与 Rows 的组合不得为 1×1。</summary>
    public int Columns
    {
        get => _columns;
        set
        {
            var v = Math.Clamp(value, 1, 6);
            SetField(ref _columns, v);
            RaiseLayoutChanged();
        }
    }

    /// <summary>卡片左上角屏幕坐标（DIP，96 DPI 逻辑像素）。</summary>
    public double X
    {
        get => _x;
        set => SetField(ref _x, double.IsFinite(value) ? value : 80);
    }

    public double Y
    {
        get => _y;
        set => SetField(ref _y, double.IsFinite(value) ? value : 80);
    }

    /// <summary>
    /// 所属显示器设备名（例如 \\.\DISPLAY1）。为空表示旧配置，按绝对坐标兼容读取。
    /// N1/Q8：新写入时同时保存相对该显示器工作区的坐标，显示器变化后可回算并钳制。
    /// </summary>
    public string? MonitorDevice { get; set; }

    /// <summary>相对所属显示器工作区左上角的 X 偏移（DIP）；为空表示旧配置。</summary>
    public double? RelativeX { get; set; }

    /// <summary>相对所属显示器工作区左上角的 Y 偏移（DIP）；为空表示旧配置。</summary>
    public double? RelativeY { get; set; }

    /// <summary>是否显示卡片下方名字。</summary>
    public bool ShowName
    {
        get => _showName;
        set => SetField(ref _showName, value);
    }

    /// <summary>名字字号（pt），范围 9..30；F2 硬上限。</summary>
    public double NameFontSize
    {
        get => _nameFontSize;
        set => SetField(ref _nameFontSize, NameStyle.Clamp(value));
    }

    /// <summary>名字字体族名称；不存在时由 WPF 自动回退。</summary>
    public string NameFontFamily
    {
        get => _nameFontFamily;
        set => SetField(ref _nameFontFamily, string.IsNullOrWhiteSpace(value) ? "Segoe UI Variable Text" : value.Trim());
    }

    /// <summary>引用条目，顺序即 B1 编号顺序。只存绝对路径，不移动原文件。</summary>
    public ObservableCollection<IconReference> Items { get; set; } = new();

    [JsonIgnore]
    public int ItemCount => Items.Count;

    [JsonIgnore]
    public bool IsNameSelected { get; set; }

    [JsonIgnore]
    public string DisplayTitle => string.IsNullOrWhiteSpace(Name) ? "未命名" : Name;

    /// <summary>
    /// 修正磁盘配置中的非法值。加载配置后、首次布局前必须调用。
    /// </summary>
    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(Name)) Name = "未命名";
        Rows = Math.Clamp(Rows, 1, 6);
        Columns = Math.Clamp(Columns, 1, 6);
        if (Rows * Columns < 2)
        {
            // 1×1 不在允许范围；优先扩成 1×2，保持横向阅读方向。
            Columns = 2;
        }
        NameFontSize = NameStyle.Clamp(NameFontSize);
        if (string.IsNullOrWhiteSpace(NameFontFamily)) NameFontFamily = "Segoe UI Variable Text";
        if (!double.IsFinite(X)) X = 80;
        if (!double.IsFinite(Y)) Y = 80;
        if (RelativeX is double rx && !double.IsFinite(rx)) RelativeX = null;
        if (RelativeY is double ry && !double.IsFinite(ry)) RelativeY = null;
        if (Items is null) Items = new ObservableCollection<IconReference>();
    }

    /// <summary>当前 B1 布局结果。每次条目或行列变化后重算，不缓存旧结果。</summary>
    [JsonIgnore]
    public GridLayoutResult Layout => GridLayoutCalculator.Calculate(Rows, Columns, Items.Count);

    /// <summary>当前布局中需要显示的大图标（按编号顺序）。</summary>
    [JsonIgnore]
    public IReadOnlyList<IconReference> LargeItems
    {
        get
        {
            var layout = Layout;
            var list = new List<IconReference>(layout.VisibleLargeCount);
            foreach (var cell in layout.Cells)
            {
                if (cell.Kind == GridCellKind.Large && cell.ItemIndex is int index && index >= 0 && index < Items.Count)
                    list.Add(Items[index]);
            }
            return list;
        }
    }

    /// <summary>当前布局中缩略区要显示的条目（最多 9 个，v1.13.4）。</summary>
    [JsonIgnore]
    public IReadOnlyList<IconReference> ThumbnailItems
    {
        get
        {
            var layout = Layout;
            var cell = layout.Cells.FirstOrDefault(c => c.Kind == GridCellKind.ThumbnailGroup);
            if (cell is null) return Array.Empty<IconReference>();
            return cell.ThumbnailIndices
                .Where(i => i >= 0 && i < Items.Count)
                .Select(i => Items[i])
                .ToArray();
        }
    }

    [JsonIgnore]
    public int HiddenOverflowCount
    {
        get
        {
            var layout = Layout;
            if (!layout.HasOverflow) return 0;
            return Math.Max(0, Items.Count - (layout.VisibleLargeCount + layout.ThumbnailItemCount));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>条目集合变化时触发，供卡片重排与配置节流保存使用。</summary>
    public void NotifyItemsChanged()
    {
        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(ItemCount));
        RaiseLayoutChanged();
    }

    private void RaiseLayoutChanged()
    {
        OnPropertyChanged(nameof(Layout));
        OnPropertyChanged(nameof(LargeItems));
        OnPropertyChanged(nameof(ThumbnailItems));
        OnPropertyChanged(nameof(HiddenOverflowCount));
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
        if (name is nameof(Name) or nameof(ShowName) or nameof(NameFontSize) or nameof(NameFontFamily))
            OnPropertyChanged(nameof(DisplayTitle));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// 一个大文件夹条目。默认只保存绝对路径（A3：不复制、不改写）；
/// v4 起桌面项改为“保管库收纳”，把文件真实移入数据目录，从而让桌面图标必然消失，
/// 拖出/移除/退出时再移回原路径（见 <see cref="Services.VaultService"/>）。
/// .lnk 保存快捷方式自身路径；TargetPath 仅用于校验和图标解析。
/// </summary>
public sealed class IconReference : INotifyPropertyChanged
{
    private string _sourcePath = string.Empty;
    private string? _targetPath;
    private string _displayName = string.Empty;
    private BitmapSource? _icon;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>要打开的原始绝对路径（.lnk、普通文件或文件夹）。</summary>
    public string SourcePath
    {
        get => _sourcePath;
        set => SetField(ref _sourcePath, value ?? string.Empty);
    }

    /// <summary>.lnk 解析出的目标绝对路径；普通文件即 SourcePath。失效时为空。</summary>
    public string? TargetPath
    {
        get => _targetPath;
        set => SetField(ref _targetPath, value);
    }

    /// <summary>用于工具提示的显示名，不参与网格编号。</summary>
    public string DisplayName
    {
        get => _displayName;
        set => SetField(ref _displayName, value ?? string.Empty);
    }

    /// <summary>.lnk 指定的图标资源路径；为空则使用目标/源文件图标。</summary>
    public string? IconPath { get; set; }

    /// <summary>.lnk 图标资源索引。</summary>
    public int IconIndex { get; set; }

    /// <summary>运行时图标，不序列化。BitmapSource 已 Freeze，可跨线程读取。</summary>
    [JsonIgnore]
    public BitmapSource? Icon
    {
        get => _icon;
        set => SetField(ref _icon, value);
    }

    /// <summary>
    /// 是否由本程序把源文件/文件夹的“隐藏”属性设置为开。
    /// 仅作为保管库收纳失败时的退化手段（跨卷、公共桌面无写权限、非桌面目录）；
    /// 拖出或移除时仅当本字段为 true 才恢复，避免误改用户原本就隐藏的文件属性。
    /// 注意：该手段依赖资源管理器“不显示隐藏文件”的设置，开启“显示隐藏文件”时图标只会变淡。
    /// </summary>
    public bool HiddenByApp { get; set; }

    /// <summary>
    /// 收纳方式（v4）。Reference = 只登记路径；Vault = 文件已在保管库中。
    /// </summary>
    public ItemStorage Storage { get; set; } = ItemStorage.Reference;

    /// <summary>
    /// 收纳前的原始桌面绝对路径（持久化）。用于还原到桌面与启动时重新收纳；
    /// 为空表示旧配置，按 <see cref="SourcePath"/> 处理。
    /// </summary>
    public string? OriginalPath { get; set; }

    /// <summary>
    /// 保管库内相对路径（相对保管库根目录，形如 “&lt;folderId&gt;\名称.lnk”，持久化）。
    /// 用相对路径而不是绝对路径，数据目录整体迁移后仍能找回文件。
    /// </summary>
    public string? VaultRelativePath { get; set; }

    /// <summary>
    /// 运行时状态：文件此刻是否确实躺在保管库里。
    /// 退出程序时文件会被移回桌面，因此不能靠 <see cref="SourcePath"/> 前缀推断。
    /// </summary>
    [JsonIgnore]
    public bool InVault { get; set; }

    /// <summary>运行时选中态，不序列化。</summary>
    [JsonIgnore]
    public bool IsSelected { get; set; }

    /// <summary>是否为快捷方式引用。</summary>
    [JsonIgnore]
    public bool IsShortcut => SourcePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

    /// <summary>当前可执行/可打开的路径：快捷方式优先使用目标，普通文件使用源路径。</summary>
    [JsonIgnore]
    public string LaunchPath => !string.IsNullOrWhiteSpace(TargetPath) ? TargetPath! : SourcePath;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
