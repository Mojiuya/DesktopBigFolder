// 文件：src\DesktopBigFolder\Services\ThemeService.cs
// 说明：读取 Windows 明暗主题与系统强调色，并把「大文件夹主题」解析成一组卡片画刷。
//       只读取注册表里的主题开关、强调色与当前壁纸文件，不读取、不上传任何文件内容。

using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Models;
using Microsoft.Win32;

namespace DesktopBigFolder.Services;

/// <summary>
/// 一张卡片当前使用的一组画刷。
///
/// 为什么需要它：卡片承载在独立的 <c>HwndSource</c> 里，这个 HwndSource 不属于
/// <see cref="Application.Windows"/>。WPF 的 <c>Application.Resources</c> 值被替换时，
/// 只会向 Application.Windows 里的窗口树广播 ResourcesChanged，独立 HwndSource 的
/// 视觉树收不到通知，于是 DynamicResource 不会重新求值——表现就是“切换主题后只有
/// 新建的卡片变色，已存在的卡片不变”。因此主题切换时由 App 把这份调色板显式下发给
/// 每一张卡片，卡片内部改为直接赋画刷（本地值），不依赖资源变更通知。
/// </summary>
/// <param name="Background">不透明模式的卡片底色（半透明渐变，遮住壁纸细节）。</param>
/// <param name="Border">描边；标准主题下为全透明。</param>
/// <param name="Text">卡片内主文字色（图标名字）。</param>
/// <param name="TextSecondary">次要文字/占位符号色。</param>
/// <param name="TileHover">图标悬停底色。</param>
/// <param name="ThumbBackground">缩略格底色。</param>
/// <param name="CornerRadiusScale">全局圆角缩放 0–1。</param>
/// <param name="IsDark">解析后的明暗结果（自动壁纸取色时按壁纸亮度决定）。</param>
/// <param name="GlassTint">v1.14.0 玻璃色调层；null = 不启用液态玻璃（退回旧底色）。</param>
/// <param name="GlassSheen">纵向光泽（上亮 → 中透 → 下微亮）。</param>
/// <param name="GlassRim">内侧高光边（上亮下暗的纵向渐变）。</param>
/// <param name="GlassOutline">外侧极淡暗线。</param>
/// <param name="GlassHover">悬停/按下时叠加的薄光。</param>
/// <param name="Style">v1.18.0：表面形式（纯色 / 静态模糊 / 实时模糊）。</param>
/// <param name="Opacity">v1.18.0：纯色形态的底色不透明度（0–1）；模糊形态恒为 1。</param>
public sealed record CardPalette(
    Brush Background,
    Brush Border,
    Brush Text,
    Brush TextSecondary,
    Brush TileHover,
    Brush ThumbBackground,
    double CornerRadiusScale = 1,
    bool IsDark = false,
    Brush? GlassTint = null,
    Brush? GlassSheen = null,
    Brush? GlassRim = null,
    Brush? GlassOutline = null,
    Brush? GlassHover = null,
    double BackdropBlur = AppearanceLimits.DefaultPanelBlurRadius,
    CardStyle Style = CardStyle.StaticBlur,
    double Opacity = AppearanceLimits.DefaultCardOpacity);

/// <summary>
/// 读取 Windows 明暗主题与系统强调色，并写入 WPF 动态资源。
///
/// 系统明暗只决定**菜单/对话框**的外观；大文件夹卡片由四种主题单独控制
/// （v1.9.0：浅色 / 深色 / 跟随系统 / 自动壁纸取色）。
/// </summary>
internal sealed class ThemeService : IDisposable
{
    private static readonly string[] PreferredFonts =
    {
        "Segoe UI Variable Text", "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI",
        "等线", "宋体", "楷体", "Arial"
    };

    private const int SPI_GETDESKWALLPAPER = 0x0073;
    private const int MaxPath = 1024;

    private bool _disposed;
    private bool _subscribed;

    public bool IsDark { get; private set; }
    public Color AccentColor { get; private set; } = Color.FromRgb(0x4C, 0xC2, 0xFF);

    /// <summary>当前大文件夹底色主题。</summary>
    public CardTheme CardTheme { get; private set; } = CardTheme.Light;

    /// <summary>
    /// v1.14.1：调色板已重建（系统明暗/强调色变化、圆角变化都会走到这里）。
    /// 卡片在独立 HwndSource 中收不到 Application.Resources 的广播，
    /// App 订阅它把新调色板逐张下发。
    /// </summary>
    public event Action? PaletteChanged;

    /// <summary>
    /// 全局圆角缩放系数（0–1）。1 = 标准圆角 60 DIP，0 = 直角。
    /// 与主题一起通过 <see cref="CardPalette"/> 下发，卡片不需要另外读配置。
    /// </summary>
    public double CornerRadiusScale { get; private set; } = AppearanceLimits.MaxCornerRadiusScale;

    /// <summary>
    /// v1.17.0：卡片壁纸模糊数值（0–30，0 = 关闭，卡片退成纯色调玻璃）。
    /// 与展开背景共用同一个配置项，通过 <see cref="CardPalette.BackdropBlur"/> 下发。
    /// </summary>
    public double BlurRadius { get; private set; } = AppearanceLimits.DefaultPanelBlurRadius;

    /// <summary>
    /// v1.18.0：当前表面形式（纯色 / 静态模糊 / 实时模糊）。
    /// 决定 <see cref="ApplyCardResources"/> 是否生成玻璃画刷，以及卡片是否铺模糊底。
    /// </summary>
    public CardStyle CardStyle { get; private set; } = CardStyle.StaticBlur;

    /// <summary>v1.18.0：纯色形态的底色不透明度（0–1）。模糊形态下不参与计算。</summary>
    public double CardOpacity { get; private set; } = AppearanceLimits.DefaultCardOpacity;

    /// <summary>解析后的“卡片是否深色”：浅色/深色直接给出，跟随系统读注册表，壁纸取色看亮度。</summary>
    public bool CardIsDark { get; private set; }

    /// <summary>壁纸取色的平均色；取不到壁纸时为 null（主题会退回实际的系统明暗）。</summary>
    public Color? WallpaperColor { get; private set; }

    /// <summary>
    /// 当前卡片调色板（默认值为浅色主题的初值，避免第一帧取到 null）。
    /// 由 <see cref="ApplyCardResources"/> 在每次主题变化后重建。
    /// </summary>
    public CardPalette Palette { get; private set; } = new(
        Freeze(new LinearGradientBrush(
            Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xDC, 0xF1, 0xF4, 0xF9), 90)),
        Freeze(new SolidColorBrush(Colors.Transparent)),
        Freeze(new SolidColorBrush(Color.FromRgb(0x20, 0x23, 0x28))),
        Freeze(new SolidColorBrush(Color.FromRgb(0x5A, 0x60, 0x6A))),
        Freeze(new SolidColorBrush(Color.FromArgb(0x24, 0x00, 0x00, 0x00))),
        Freeze(new SolidColorBrush(Color.FromArgb(0x22, 0x00, 0x00, 0x00))),
        AppearanceLimits.MaxCornerRadiusScale,
        false);

    /// <summary>设置四种卡片主题之一并立即刷新卡片资源；不重启、不重建窗口。</summary>
    public void SetCardTheme(CardTheme theme)
    {
        if (_disposed) return;
        // 壁纸取色要重新读一次壁纸：用户可能刚好换了壁纸。
        if (theme == CardTheme.Wallpaper) WallpaperColor = null;
        CardTheme = theme;
        ApplyCardResources();
    }

    /// <summary>
    /// 设置全局圆角缩放（0–1），只重建调色板里的这个值；
    /// 卡片会在下一次 <c>ApplyBounds</c> 时按新圆角重排（圆角变化不影响尺寸，只需重绘）。
    /// </summary>
    /// <summary>v1.17.0：设置模糊数值（同时影响卡片玻璃与展开背景）；变化时重建调色板。</summary>
    public void SetBlurRadius(double radius)
    {
        if (_disposed) return;
        var clamped = AppearanceLimits.ClampBlurRadius(radius);
        if (Math.Abs(BlurRadius - clamped) < 1e-6) return;
        BlurRadius = clamped;
        ApplyCardResources();
    }

    public void SetCornerRadiusScale(double scale)
    {
        if (_disposed) return;
        var clamped = AppearanceLimits.ClampCornerScale(scale);
        if (Math.Abs(CornerRadiusScale - clamped) < 1e-6) return;
        CornerRadiusScale = clamped;
        ApplyCardResources();
    }

    /// <summary>
    /// v1.18.0：切换表面形式（纯色 / 静态模糊 / 实时模糊）。
    ///
    /// 纯色形态会把玻璃画刷置空，卡片据此折叠玻璃层、改用不透明底色；
    /// 两种模糊形态仍走玻璃层，只是底面来源不同（壁纸瓦片 / 实时抓帧），
    /// 那个差别由卡片与 App 的抓帧管线处理，调色板本身一致。
    /// </summary>
    public void SetCardStyle(CardStyle style)
    {
        if (_disposed) return;
        if (CardStyle == style) return;
        CardStyle = style;
        ApplyCardResources();
    }

    /// <summary>v1.18.0：设置纯色形态的底色不透明度（0–1），变化时只重建调色板。</summary>
    public void SetCardOpacity(double opacity)
    {
        if (_disposed) return;
        var clamped = AppearanceLimits.ClampCardOpacity(opacity);
        if (Math.Abs(CardOpacity - clamped) < 1e-4) return;
        CardOpacity = clamped;
        // 不广播 PaletteChanged：透明度只改底色画刷，App 会用轻量通道逐窗下发，
        // 避免每滑一格就让九张卡片重建一次图标网格。
        ApplyCardResources(notify: false);
    }

    /// <summary>
    /// 壁纸换过之后重新取色；只在“自动壁纸取色”主题下需要，其它主题直接返回。
    /// </summary>
    public void RefreshWallpaperColor()
    {
        if (_disposed || CardTheme != CardTheme.Wallpaper) return;
        WallpaperColor = null;
        ApplyCardResources();
        // v1.13.6：把取到的新色写进日志，换壁纸后可直接核对是否真的换了色。
        LogService.Info(WallpaperColor is { } color
            ? $"壁纸取色已刷新：#{color.R:X2}{color.G:X2}{color.B:X2}"
            : "壁纸取色未取到平均色，卡片暂用系统明暗。");
    }

    public void Apply()
    {
        if (_disposed) return;
        IsDark = ReadIsDark();
        AccentColor = ReadAccentColor();

        var resources = Application.Current?.Resources;
        if (resources is null) return;

        // 菜单/展开面板继续跟随系统明暗；卡片底色由卡片主题单独控制。
        Color textPrimary = IsDark ? Color.FromRgb(0xF4, 0xF6, 0xFA) : Color.FromRgb(0x1B, 0x1D, 0x22);
        Color textSecondary = IsDark ? Color.FromRgb(0xB7, 0xBD, 0xC8) : Color.FromRgb(0x4B, 0x51, 0x5D);
        Color menuBackground = IsDark ? Color.FromArgb(0xF8, 0x20, 0x23, 0x28) : Color.FromArgb(0xF8, 0xFB, 0xFC, 0xFE);

        resources["TextPrimaryBrush"] = Freeze(new SolidColorBrush(textPrimary));
        resources["TextSecondaryBrush"] = Freeze(new SolidColorBrush(textSecondary));
        resources["AccentBrush"] = Freeze(new SolidColorBrush(AccentColor));
        resources["AccentSoftBrush"] = Freeze(new SolidColorBrush(Color.FromArgb(0x38, AccentColor.R, AccentColor.G, AccentColor.B)));
        resources["MenuBackgroundBrush"] = Freeze(new SolidColorBrush(menuBackground));
        // v1.14.0：菜单边也改成“上亮下暗”的玻璃边，与卡片 rim 同一套语言；
        // 纯色描边在深色壁纸上会显得像一条硬线。
        resources["MenuBorderBrush"] = Freeze(new LinearGradientBrush(
            IsDark ? Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x3C, 0x00, 0x00, 0x00),
            IsDark ? Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0A, 0x00, 0x00, 0x00),
            90));
        resources["SelectionBrush"] = Freeze(new SolidColorBrush(
            Color.FromArgb(0x40, AccentColor.R, AccentColor.G, AccentColor.B)));
        resources["ResizeHintBackgroundBrush"] = Freeze(new SolidColorBrush(
            Color.FromArgb(0xE6, 0x20, 0x23, 0x28)));
        resources["NameShadowColor"] = Color.FromArgb(0xE6, 0x00, 0x00, 0x00);
        resources["NameForegroundBrush"] = Freeze(new SolidColorBrush(Colors.White));
        resources["NameOutlineBrush"] = Freeze(new SolidColorBrush(Color.FromArgb(0xE6, 0x00, 0x00, 0x00)));

        // v1.9.0：菜单的悬停/选中底色跟随系统明暗，而不是卡片主题——
        // 托盘菜单是系统级 UI，用户期望它和资源管理器一致。
        resources["MenuHoverBrush"] = Freeze(new SolidColorBrush(
            IsDark ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0x00, 0x00, 0x00)));
        resources["MenuHoverStrongBrush"] = Freeze(new SolidColorBrush(
            IsDark ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0F, 0x00, 0x00, 0x00)));
        // v1.10.0：单选项“已选中”的整行底色。深色下提亮一点，浅色下才看得出来。
        resources["MenuSelectedBrush"] = Freeze(new SolidColorBrush(Color.FromArgb(
            IsDark ? (byte)0x30 : (byte)0x22, AccentColor.R, AccentColor.G, AccentColor.B)));
        resources["MenuSeparatorBrush"] = Freeze(new SolidColorBrush(
            IsDark ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0x00, 0x00, 0x00)));
        // 滑块：底槽（未选部分）与填充（已选部分）。填充用系统强调色。
        resources["SliderTrackBrush"] = Freeze(new SolidColorBrush(
            IsDark ? Color.FromArgb(0x66, 0x9A, 0x9A, 0x9A) : Color.FromArgb(0x66, 0x8A, 0x8A, 0x8A)));
        resources["SliderFillBrush"] = Freeze(new SolidColorBrush(AccentColor));
        resources["SliderThumbBrush"] = Freeze(new SolidColorBrush(Colors.White));

        ApplyCardResources();

        if (!_subscribed)
        {
            try
            {
                SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
                // v1.14.1：Windows 10/11 改“主题色”只广播 WM_SETTINGCHANGE，
                // UserPreferenceChanged 不一定触发；SystemParameters 的 WindowGlassColor
                // 会同步刷新，这条通道能把强调色变化接住。
                SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
                _subscribed = true;
            }
            catch (Exception ex)
            {
                LogService.Warn($"主题变化监听不可用：{ex.GetType().Name}");
            }
        }

        LogService.Info($"主题已应用：systemDark={IsDark}, cardTheme={CardTheme}, cardDark={CardIsDark}, " +
                        $"accent=#{AccentColor.R:X2}{AccentColor.G:X2}{AccentColor.B:X2}");
    }

    /// <summary>
    /// 把四种卡片主题解析成一套画刷。
    ///
    /// 浅色/深色是固定配方；跟随系统读注册表；自动壁纸取色解码当前壁纸、
    /// 取平均色并按亮度选浅底或深底，再把底色染向该色相。
    /// 取不到壁纸（纯色桌面、权限受限）时自动退回“跟随系统”，不会留下半成品状态。
    /// </summary>
    private void ApplyCardResources(bool notify = true)
    {
        var resources = Application.Current?.Resources;
        if (resources is null) return;

        bool dark;
        Color? tint = null;
        // v1.14.1：跟随系统 = 系统明暗 **+ 系统主题色（强调色）**。
        // 旧实现只读了明暗，卡片永远是中性灰白/深灰，用户看到的就是“跟随系统没生效”。
        bool accentTint = false;
        switch (CardTheme)
        {
            case CardTheme.Dark:
                dark = true;
                break;
            case CardTheme.System:
                dark = ReadIsDark();
                // 强调色随系统主题走；单独再读一次，保证 SetCardTheme 之后
                // 不必等 Apply() 也能拿到正确的主题色。
                AccentColor = ReadAccentColor();
                tint = AccentColor;
                accentTint = true;
                break;
            case CardTheme.Wallpaper:
                tint = EnsureWallpaperColor();
                // 亮度阈值 0.58：偏亮的壁纸配浅色卡片，偏暗的配深色卡片。
                dark = tint is null ? ReadIsDark() : Luminance(tint.Value) < 0.58;
                break;
            default:
                dark = false;
                break;
        }
        CardIsDark = dark;

        // 基础配方（不取壁纸色时的“纯净”版本）。
        // 浅色：白到淡蓝灰的轻微渐变；深色：中性深灰，避免发蓝。
        // v1.18.0：先算出**不透明**的上下两色，最后统一按形态/透明度加 alpha——
        // 旧实现把 alpha 写死在颜色里（0xE8/0xDC），做不出“透明度百分比可调”。
        Color cardTopColor = dark ? Color.FromRgb(0x2E, 0x31, 0x38) : Color.FromRgb(0xFF, 0xFF, 0xFF);
        Color cardBottomColor = dark ? Color.FromRgb(0x18, 0x1A, 0x1F) : Color.FromRgb(0xF1, 0xF4, 0xF9);
        if (tint is { } wallpaper)
        {
            // 壁纸取色：把平均色混向白/黑，保留色相但压住饱和度，
            // 否则鲜艳壁纸会把卡片染成一块荧光色。
            Color baseColor = Blend(wallpaper, dark ? Colors.Black : Colors.White, dark ? 0.72 : 0.80);
            if (accentTint)
            {
                // 强调色比壁纸平均色鲜艳得多（常见 #0078D4 一类纯色），再压一层，
                // 让它只作为“冷/暖倾向”透出来，不至于把白卡染成蓝卡。
                baseColor = Blend(baseColor, dark ? Colors.Black : Colors.White, 0.34);
            }
            cardTopColor = baseColor;
            cardBottomColor = Blend(baseColor, dark ? Colors.Black : Colors.White, 0.12);
        }

        // v1.18.0：透明度只在纯色形态下生效。
        // 两种模糊形态的底色被玻璃层完全遮住（CardBorder.Background = Transparent），
        // 这里若也跟着缩放 alpha，一旦玻璃降级就会露出半透明的底色，观感不一致；
        // 因此模糊形态保持与 v1.17.0 相同的固定 alpha（0xE8/0xDC）。
        bool solid = CardStyle == CardStyle.Solid;
        byte topAlpha = solid
            ? (byte)Math.Round(255 * CardOpacity)
            : (byte)0xE8;
        byte bottomAlpha = solid
            ? (byte)Math.Round(0xED * CardOpacity)
            : (byte)0xDC;
        Color cardTop = WithAlpha(cardTopColor, topAlpha);
        Color cardBottom = WithAlpha(cardBottomColor, bottomAlpha);

        Color cardText = dark ? Color.FromRgb(0xF4, 0xF6, 0xFA) : Color.FromRgb(0x20, 0x23, 0x28);
        Color cardSecondary = dark ? Color.FromRgb(0xB7, 0xBD, 0xC8) : Color.FromRgb(0x5A, 0x60, 0x6A);

        // 描边保持全透明：边缘由投影与渐变明暗差定义（v1.7 起的既定视觉，没有轮廓线）。
        var border = Color.FromArgb(0x00, 0x00, 0x00, 0x00);

        resources["CardBackgroundBrush"] = Freeze(new LinearGradientBrush(cardTop, cardBottom, 90));
        resources["CardBorderBrush"] = Freeze(new SolidColorBrush(border));
        resources["CardTextBrush"] = Freeze(new SolidColorBrush(cardText));
        resources["CardTextSecondaryBrush"] = Freeze(new SolidColorBrush(cardSecondary));
        resources["TileHoverBrush"] = Freeze(new SolidColorBrush(
            dark ? Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x24, 0x00, 0x00, 0x00)));
        resources["ThumbBackgroundBrush"] = Freeze(new SolidColorBrush(
            dark ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x22, 0x00, 0x00, 0x00)));
        resources["PanelBorderBrush"] = Freeze(new SolidColorBrush(
            IsDark ? Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x45, 0x00, 0x00, 0x00)));
        resources["SnapGuideBrush"] = Freeze(new SolidColorBrush(
            Color.FromArgb(0xF0, AccentColor.R, AccentColor.G, AccentColor.B)));

        // 卡片调色板：与上面写入的资源同源，供 App 显式下发给已存在的卡片。
        // v1.14.0：同时生成一套“液态玻璃”画刷（配方参考 wisland 的 theme.py / island.py）：
        //   深色 tint(28,28,34,132) / rim 白 60→14 / outline 黑 70；
        //   浅色 tint(238,240,245,180) / rim 白 200→60 / outline 黑 40；
        //   自动壁纸取色时 tint 用壁纸平均色（保留色相），让玻璃与桌面同调。
        // v1.18.0：纯色形态**不生成**玻璃画刷（GlassTint=null）。卡片看到 null 就会
        // 折叠玻璃层、改用上面的不透明底色——这是“纯色卡片”的实现方式，
        // 也顺带复用了原本的“玻璃降级”路径，不需要在卡片里新写一套分支。
        var glass = solid
            ? default((Brush Tint, Brush Sheen, Brush Rim, Brush Outline, Brush Hover))
            : BuildGlass(tint, dark, accentTint);
        Palette = new CardPalette(
            (Brush)resources["CardBackgroundBrush"],
            (Brush)resources["CardBorderBrush"],
            (Brush)resources["CardTextBrush"],
            (Brush)resources["CardTextSecondaryBrush"],
            (Brush)resources["TileHoverBrush"],
            (Brush)resources["ThumbBackgroundBrush"],
            CornerRadiusScale,
            dark,
            glass.Tint,
            glass.Sheen,
            glass.Rim,
            glass.Outline,
            glass.Hover,
            BlurRadius,
            CardStyle,
            solid ? CardOpacity : 1.0);

        if (notify) PaletteChanged?.Invoke();
    }
    /// <summary>
    /// 生成液态玻璃的四层画刷（v1.14.0）。
    /// 数值取自 wisland 的深/浅色色板，并按“卡片背后一定有壁纸模糊”做了微调：
    /// tint 的 alpha 比 wisland 略低一点，让模糊纹理能透出来。
    /// </summary>
    private static (Brush Tint, Brush Sheen, Brush Rim, Brush Outline, Brush Hover) BuildGlass(
        Color? wallpaperTint, bool dark, bool accent = false)
    {
        Color tintColor;
        if (dark)
        {
            // 深色：接近 wisland 的 (28,28,34,120)，略提亮到 132 保住图标对比度。
            tintColor = Color.FromArgb(0x84, 0x1C, 0x1C, 0x22);
        }
        else
        {
            // 浅色：wisland 用 (238,240,245,205) 保证小字可读；这里 180 留一点透光。
            tintColor = Color.FromArgb(0xB4, 0xEE, 0xF0, 0xF5);
        }

        if (wallpaperTint is { } average)
        {
            // 自动壁纸取色：把平均色混向黑/白压住饱和度，再作为玻璃色调——
            // 卡片与壁纸同色相，模糊底透出来时不会“两层颜色打架”。
            // 跟随系统时来源是强调色，比壁纸平均色纯净得多，要再压一层才不刺眼。
            Color blended = Blend(average, dark ? Colors.Black : Colors.White,
                accent ? (dark ? 0.88 : 0.92) : (dark ? 0.66 : 0.78));
            tintColor = WithAlpha(blended, dark ? (byte)0x88 : (byte)0x9E);
        }

        var tint = Freeze(new SolidColorBrush(tintColor));

        var sheen = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        // 纵向光泽：顶部一层很薄的白，中央全透，底部回一点点（wisland 26/0/10）。
        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)0x12 : (byte)0x1E, 0xFF, 0xFF, 0xFF), 0));
        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.52));
        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)0x08 : (byte)0x0C, 0xFF, 0xFF, 0xFF), 1));
        sheen.Freeze();

        // 高光边：上亮下暗。深色 60→14，浅色 200→60（wisland 的 rim1/rim2）。
        var rim = new LinearGradientBrush(
            Color.FromArgb(dark ? (byte)0x3C : (byte)0xC8, 0xFF, 0xFF, 0xFF),
            Color.FromArgb(dark ? (byte)0x0E : (byte)0x3C, 0xFF, 0xFF, 0xFF), 90);
        rim.Freeze();

        // 外侧暗线：让玻璃与壁纸之间有“薄薄一片”的边界，而不是糊在一起。
        var outline = Freeze(new SolidColorBrush(
            Color.FromArgb(dark ? (byte)0x46 : (byte)0x28, 0x00, 0x00, 0x00)));

        // 悬停薄光：深色提白、浅色压深一点（wisland 的 hover: 白 30 / 黑 14）。
        var hover = Freeze(new SolidColorBrush(dark
            ? Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x0E, 0x00, 0x00, 0x00)));

        return (tint, sheen, rim, outline, hover);
    }

    // ---------------------------------------------------------------------
    // 壁纸取色
    // ---------------------------------------------------------------------

    /// <summary>
    /// 解码当前壁纸并计算平均色（缩到 24px 宽再统计，既快又不会被细节干扰）。
    /// 结果缓存在 <see cref="WallpaperColor"/>：只有换主题或换壁纸时才重新解码。
    /// </summary>
    private Color? EnsureWallpaperColor()
    {
        if (WallpaperColor is { } cached) return cached;
        try
        {
            var path = GetWallpaperPath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = 24;
            // v1.13.6：用文件流而不是 UriSource。
            // ① URI 形式在“路径不变、内容被覆盖”的场景（Windows 幻灯片每一轮都重写
            //    TranscodedWallpaper）下可能命中 WPF 的解码缓存，读出来的还是上一张；
            // ② FileShare.ReadWrite | Delete 允许壁纸服务正在写入时也能读，
            //    避免换图瞬间抛异常导致主题退回系统明暗（视觉上就是“没取到色”）。
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
            {
                image.StreamSource = stream;
                image.EndInit();
            }
            image.Freeze();

            var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            converted.Freeze();
            int width = converted.PixelWidth;
            int height = converted.PixelHeight;
            if (width < 1 || height < 1) return null;

            int stride = width * 4;
            var pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);

            // 逐像素按 sRGB 直接平均：壁纸取色只求“整体色调”，不需要线性化，
            // 保持与视觉直观一致的亮度关系（线性平均会把中间调算得更亮）。
            long b = 0, g = 0, r = 0, count = 0;
            for (int i = 0; i + 3 < pixels.Length; i += 4)
            {
                b += pixels[i];
                g += pixels[i + 1];
                r += pixels[i + 2];
                count++;
            }
            if (count == 0) return null;

            var average = Color.FromRgb((byte)(r / count), (byte)(g / count), (byte)(b / count));
            WallpaperColor = average;
            return average;
        }
        catch (Exception ex)
        {
            LogService.Warn($"壁纸取色失败，主题退回跟随系统：{ex.GetType().Name}");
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

    [System.Runtime.InteropServices.DllImport("user32.dll",
        CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(int action, int param, System.Text.StringBuilder buffer, int winIni);

    /// <summary>相对亮度（0–1，sRGB 权重）。用于判断壁纸该配浅色还是深色卡片。</summary>
    public static double Luminance(Color color)
        => (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;

    /// <summary>按比例把 a 混向 b（amount=0 返回 a，1 返回 b）。</summary>
    public static Color Blend(Color a, Color b, double amount)
    {
        double t = double.IsFinite(amount) ? Math.Clamp(amount, 0, 1) : 0;
        return Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    public IReadOnlyList<string> GetFontChoices()
    {
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var family in Fonts.SystemFontFamilies)
            {
                installed.Add(family.Source);
                foreach (var name in family.FamilyNames.Values)
                    installed.Add(name);
            }
        }
        catch { }

        var list = new List<string>();
        foreach (var font in PreferredFonts)
        {
            if (installed.Contains(font) && !list.Contains(font, StringComparer.OrdinalIgnoreCase))
                list.Add(font);
        }
        foreach (var font in installed.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).Take(8))
        {
            if (!list.Contains(font, StringComparer.OrdinalIgnoreCase))
                list.Add(font);
        }
        return list;
    }

    private static bool ReadIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch
        {
            return false;
        }
    }

    private static Color ReadAccentColor()
    {
        // v1.14.1：优先读 DWM\AccentColor——这才是“设置 → 个性化 → 颜色”里
        // 用户选中的系统主题色（0xAABBGGRR，注意是 BGR 顺序）。
        // 旧实现只读 ColorizationColor，它是主题色与透明效果混合后的值，
        // 关闭“透明效果”时还会明显偏移。
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int accentRaw)
            {
                uint v = unchecked((uint)accentRaw);
                var accent = Color.FromRgb((byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF));
                if (accent.R + accent.G + accent.B > 30) return accent;
            }
        }
        catch { }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("ColorizationColor") is int raw)
            {
                uint value = unchecked((uint)raw);
                var color = Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
                if (color.R + color.G + color.B > 30) return color;
            }
        }
        catch { }

        try
        {
            var glass = SystemParameters.WindowGlassColor;
            if (glass.R + glass.G + glass.B > 30) return glass;
        }
        catch { }

        return Color.FromRgb(0x4C, 0xC2, 0xFF);
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed) return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed) return;
            Apply();
            // 壁纸可能刚换过：自动取色主题要重新采样一次。
            if (CardTheme == CardTheme.Wallpaper) RefreshWallpaperColor();
        }));
    }

    /// <summary>
    /// v1.14.1：系统主题色变化（Windows 10/11 改强调色只发 WM_SETTINGCHANGE）。
    /// 只关心玻璃色/玻璃画刷这两条属性，其它系统参数变化与主题无关。
    /// </summary>
    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.PropertyName is not (nameof(SystemParameters.WindowGlassColor) or nameof(SystemParameters.WindowGlassBrush)))
            return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed) return;
            Apply();
            LogService.Info("系统主题色已变化，卡片配色已重新下发。");
        }));
    }

    /// <summary>
    /// 菜单里使用的强调色画刷（v1.9.0 起统一出口，v1.10.0 供开关/选中底色复用）。
    ///
    /// 两道保护：
    ///  ① DWM 的 ColorizationColor 自带 alpha（常见 0xC4），半透明强调色叠在浅色菜单上会淡成灰，
    ///     看起来像“没有填充/开关没打开”，这里强制不透明；
    ///  ② 强调色可能接近中性灰或过亮（自动取色），此时换标准蓝，保证与白/黑底都有足够对比。
    /// </summary>
    public static Brush MenuAccentBrush()
    {
        var fallback = Color.FromRgb(0x00, 0x67, 0xC0);   // Win11 默认强调蓝
        if (Application.Current?.TryFindResource("AccentBrush") is not SolidColorBrush brush)
            return Freeze(new SolidColorBrush(fallback));

        var color = brush.Color;
        if (color.A < 255) color = Color.FromRgb(color.R, color.G, color.B);
        int max = Math.Max(color.R, Math.Max(color.G, color.B));
        int min = Math.Min(color.R, Math.Min(color.G, color.B));
        if (max - min < 24 || Luminance(color) > 0.70) color = fallback;
        return Freeze(new SolidColorBrush(color));
    }

    /// <summary>单选项“已选中”的整行底色：强调色的低透明度版本。</summary>
    public static Brush MenuAccentSoftBrush(byte alpha = 0x26)
    {
        var accent = MenuAccentBrush();
        if (accent is not SolidColorBrush solid) return accent;
        var color = solid.Color;
        return Freeze(new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B)));
    }

    /// <summary>滑块/开关的未选轨道色：跟随明暗主题。</summary>
    public static Brush MenuTrackBrush()
        => Application.Current?.TryFindResource("SliderTrackBrush") as Brush
           ?? Freeze(new SolidColorBrush(Color.FromArgb(0x66, 0x8A, 0x8A, 0x8A)));

    private static T Freeze<T>(T brush) where T : Freezable
    {
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_subscribed)
        {
            try { SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged; } catch { }
            try { SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged; } catch { }
            _subscribed = false;
        }
    }
}
