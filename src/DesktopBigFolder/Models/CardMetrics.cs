// 文件：src\DesktopBigFolder\Models\CardMetrics.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.Windows;

namespace DesktopBigFolder.Models;

/// <summary>
/// 卡片几何计算。C4 的骨架优先级最高：
///  - 内边距 = 格间距的一半，于是「卡片边缘→图标」与「图标→图标」是同一个数值（12 DIP）；
///  - 圆角是所有行列组合共用的固定值，以 3×3 卡片为基准（v1.6.0 统一）；
///  - 缩略区外框与一个大图标格**同尺寸**，缩略小图标约为大图标的 40%–45%；
///  - 名字在卡片下方，不占网格空间。
///
/// v1.13.0 对齐约束（这也是本类唯一的“真值”）：
///   CardWidth  = Columns × CellSize + 2 × Padding
///   CardHeight = Rows    × CellSize + 2 × Padding
/// 卡片描边**不占布局**（见 BigFolderCard.xaml 的 CardStroke），
/// 因此上面两式在屏幕上成立，右侧/底部的留白不会比左侧/顶部少。
/// </summary>
public sealed record CardMetrics(
    double CardWidth,
    double CardHeight,
    double CellSize,
    double Gap,
    double Padding,
    double CornerRadius,
    double IconSize,
    double ThumbnailSize,
    double LabelHeight,
    double WindowWidth,
    double WindowHeight)
{
    public const double BaseCell = 100;
    public const double GapSize = 12;

    /// <summary>
    /// 内边距（v1.13.0：由 8 改为 GapSize/2）。
    ///
    /// 旧值 8 让「卡片边缘→图标」= 8 + Gap/2 = 14，而「图标→图标」= 12，
    /// 四边看上去会比格间距“多一圈”；不同行列组合下这 2px 的差值还会被
    /// 不同的列数放大成肉眼可见的不齐。取一半间距后两种距离都等于 12。
    /// </summary>
    public const double PaddingSize = GapSize / 2;

    public const double WindowMargin = 6;
    public const double NameGap = 7;
    public const double NameLineHeight = 24;

    /// <summary>
    /// 缩略小图标之间的缝隙（v1.13.2 起缩略区不再有内衬与描边，
    /// 2×缩略 + 本缝隙 = 一个大图标脚位）。
    /// </summary>
    public const double ThumbnailGap = 3;

    /// <summary>
    /// 角落缩放手柄沿对角线的内推距离（v1.14.1）。
    ///
    /// 卡片是分层窗口：**alpha = 0 的像素对鼠标是穿透的**。
    /// 圆角 r 的 45° 弧点距角 0.293r，圆角越大，方形角落落在透明区里越多；
    /// 把 16×16 手柄的中心放到弧点上（内推 0.293r − 8），
    /// 手柄就整块压在可见像素上——圆角调到 60 px 也能拖行列。
    /// </summary>
    public static double CornerGripInset(double radius, double gripSize = 16)
        => Math.Max(0, radius * 0.293 - gripSize / 2);

    /// <summary>
    /// 圆角相对卡片短边的上限比例。
    /// 60 的固定圆角放到 112 高的 1×2 卡片上会变成“胶囊”，与 3×3 的圆角矩形
    /// 完全不是同一种形状；收在 0.34 以内，小卡片仍是圆角矩形，看起来才整齐。
    /// </summary>
    public const double CornerRadiusMaxRatio = 0.34;

    /// <summary>圆角相对基准卡片短边的比例（沿用 v3 以来 3×3 卡片的取值）。</summary>
    public const double CornerRadiusRatio = 0.14;

    /// <summary>
    /// 标准圆角（v1.9.0）。参考视频里 3×3 容器的圆角约为宽度的 17%，
    /// 换算到 316 DIP 的 3×3 卡片约 54 DIP；这里取 60 让“更圆”的观感更明确，
    /// 同样是**固定常量**，不随行列变化——沿用 v1.6.0「圆角属于全局视觉令牌」的结论。
    /// 圆角滑块以它为最大值，可一路缩到 0（直角）。
    /// </summary>
    public const double StandardCornerRadius = 60;

    /// <summary>
    /// 根据行列和可用桌面区域计算尺寸，避免 6×6 在 1366×768 上溢出。
    /// nameFontSizePoints 为 pt；这里换算成 DIP 后动态增加名字行高度，确保 30pt 不压住卡片。
    /// cornerRadiusScale 是全局圆角滑块：1 = 标准圆角，0 = 直角。
    /// </summary>
    public static CardMetrics Calculate(int rows, int columns, Rect workArea, bool showName,
        double nameFontSizePoints = NameStyle.DefaultFontSize, double cornerRadiusScale = 1)
    {
        rows = Math.Clamp(rows, 1, 6);
        columns = Math.Clamp(columns, 1, 6);
        double maxCardWidth = Math.Max(180, Math.Min(640, workArea.Width * 0.46));
        double maxCardHeight = Math.Max(140, Math.Min(640, workArea.Height * 0.68));

        double byWidth = (maxCardWidth - 2 * PaddingSize) / columns;
        double byHeight = (maxCardHeight - 2 * PaddingSize) / rows;
        double cell = Math.Min(BaseCell, Math.Min(byWidth, byHeight));
        cell = Math.Max(52, cell);

        double cardWidth = columns * cell + 2 * PaddingSize;
        double cardHeight = rows * cell + 2 * PaddingSize;
        double shortSide = Math.Min(cardWidth, cardHeight);
        // 圆角固定为标准常量；只对极小的单行/单列卡片做安全收敛，
        // 避免圆角超过短边一半后出现“两头半圆”的退化形状。
        // 先乘全局缩放系数（0 = 直角），再做同一个安全收敛。
        double scale = double.IsFinite(cornerRadiusScale) ? Math.Clamp(cornerRadiusScale, 0, 1) : 1;
        double radius = Math.Min(StandardCornerRadius * scale, shortSide * CornerRadiusMaxRatio);
        double icon = cell * 0.56;
        // v1.13.2：缩略区 = 一个图标脚位，2×2 小图标把这块铺满
        // （2×26.5 + 3 = 56）。旧算法还留着一圈“内衬 + 描边”，
        // 缩略图标因此又小一圈，摆在大图标旁边像没对齐。
        double thumb = Math.Max(8, (icon - ThumbnailGap) / 2);
        // F2：字号是 pt，WPF FontSize 是 DIP；30pt 时名字行约 55DIP，必须让窗口同步增高。
        double nameDips = NameStyle.ToDips(nameFontSizePoints);
        double labelLine = Math.Max(NameLineHeight, nameDips * 1.35 + 2);
        double label = showName ? NameGap + labelLine : 0;

        double windowWidth = cardWidth + WindowMargin * 2;
        double windowHeight = cardHeight + label + WindowMargin * 2 + (showName ? 2 : 0);
        return new CardMetrics(cardWidth, cardHeight, cell, GapSize, PaddingSize, radius,
            icon, thumb, label, windowWidth, windowHeight);
    }
}
