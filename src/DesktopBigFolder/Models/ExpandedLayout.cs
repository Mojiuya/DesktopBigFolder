// 文件：src\DesktopBigFolder\Models\ExpandedLayout.cs
// 说明：全屏沉浸展开视图的网格布局与“图标飞入”起始变换的纯计算逻辑。
//       与动画/控件分离，便于 --selftest 直接验证。

using System.Windows;

namespace DesktopBigFolder.Models;

/// <summary>
/// 全屏展开视图的一页网格参数（单位 DIP，坐标系原点为内容区左上角）。
/// </summary>
/// <param name="Columns">列数（3–6）。</param>
/// <param name="Rows">每页行数（1–5）。</param>
/// <param name="PerPage">每页可容纳的图标数 = Columns × Rows。</param>
/// <param name="PageCount">总页数，至少 1。</param>
/// <param name="CellWidth">单元宽度。</param>
/// <param name="CellHeight">单元高度（含图标下方的名字行）。</param>
/// <param name="IconSize">图标绘制边长。</param>
/// <param name="OriginX">网格整体居中后第一列左边缘的 X。</param>
/// <param name="OriginY">网格整体居中后第一行上边缘的 Y。</param>
public sealed record ExpandedLayout(
    int Columns,
    int Rows,
    int PerPage,
    int PageCount,
    double CellWidth,
    double CellHeight,
    double IconSize,
    double OriginX,
    double OriginY)
{
    /// <summary>网格实际占用的宽度。</summary>
    public double GridWidth => Columns * CellWidth;

    /// <summary>网格实际占用的高度。</summary>
    public double GridHeight => Rows * CellHeight;
}

/// <summary>
/// 全屏沉浸展开视图的布局计算。
///
/// 参考视频里手机端是固定 3 列 + 底部页码点；桌面屏宽得多，固定 3 列会让
/// 十几个图标散在一条竖线上、大量留白，所以这里按“单元最小宽度”推列数，
/// 并夹在 3–6 列之间：窄屏仍得到手机那种 3 列观感，宽屏最多 6 列保持呼吸感。
/// 单页放不下时按页翻动（底部页码点就是页数），翻页与拖动排序都以“当前页”为单位。
/// </summary>
public static class ExpandedLayoutCalculator
{
    /// <summary>
    /// 每一列期望占用的横向空间。列数 ≈ 内容区宽度 / 该值：
    /// 1920 屏 → 6 列，3440 超宽屏 → 8 列，窄屏 → 3 列（参考视频的手机观感）。
    /// </summary>
    public const double ColumnUnitWidth = 300;

    /// <summary>单元最小宽度。</summary>
    public const double MinCellWidth = 180;

    /// <summary>单元最大宽度：再宽图标之间会散得太开。</summary>
    public const double MaxCellWidth = 300;

    /// <summary>
    /// 网格宽度相对内容区宽度的目标比例（1 / 1.45 ≈ 69%），
    /// 剩下的留白就是两侧的“呼吸区”，避免图标贴到屏幕边缘。
    /// </summary>
    public const double GridDensity = 1.45;

    /// <summary>单元高宽比（图标 + 名字行）。</summary>
    public const double CellAspect = 1.24;

    /// <summary>图标占单元宽度的比例。</summary>
    public const double IconRatio = 0.6;

    public const double MinIconSize = 104;
    public const double MaxIconSize = 190;

    public const int MinColumns = 3;
    public const int MaxColumns = 8;
    public const int MaxRows = 5;

    /// <summary>
    /// 计算当前内容区下的一页网格。
    /// </summary>
    /// <param name="area">可用内容区（已扣掉标题与底部页码区，不含左右留白）。</param>
    /// <param name="itemCount">条目总数，用于推导页数。</param>
    public static ExpandedLayout Calculate(Size area, int itemCount)
    {
        double width = Math.Max(1, double.IsFinite(area.Width) ? area.Width : 1);
        double height = Math.Max(1, double.IsFinite(area.Height) ? area.Height : 1);
        int count = Math.Max(0, itemCount);

        int columns = (int)Math.Round(width / ColumnUnitWidth);
        columns = Math.Clamp(columns, MinColumns, MaxColumns);

        double cellWidth = Math.Clamp(width / (columns * GridDensity), MinCellWidth, MaxCellWidth);
        cellWidth = Math.Max(1, cellWidth);
        double cellHeight = cellWidth * CellAspect;

        int rowsFit = Math.Clamp((int)Math.Floor(height / cellHeight), 1, MaxRows);
        // 行数取「装得下的行数」与「条目实际需要的行数」的较小值：
        // 只有 12 个条目时不撑满 3 行，网格才会真正居中、不会顶部堆满底部空荡。
        int rowsNeeded = count <= 0 ? 1 : (int)Math.Ceiling(count / (double)columns);
        int rows = Math.Clamp(Math.Min(rowsFit, Math.Max(1, rowsNeeded)), 1, MaxRows);
        // 极端窄高比下面：连一行都放不下时，按可用高度压缩单元高度，保证图标不出界。
        if (rows * cellHeight > height)
            cellHeight = Math.Max(1, height / rows);

        int perPage = Math.Max(1, columns * rows);
        int pageCount = Math.Max(1, (int)Math.Ceiling(count / (double)perPage));

        double icon = Math.Clamp(cellWidth * IconRatio, MinIconSize, MaxIconSize);

        // 网格在内容区里居中：上下留白由标题/页码承担，左右留白对称。
        double originX = (width - columns * cellWidth) / 2;
        double originY = (height - rows * cellHeight) / 2;

        return new ExpandedLayout(columns, rows, perPage, pageCount, cellWidth, cellHeight,
            icon, originX, originY);
    }

    /// <summary>某个全局索引落在第几页（0 基）。</summary>
    public static int PageOf(int index, ExpandedLayout layout)
        => Math.Clamp(index / Math.Max(1, layout.PerPage), 0, Math.Max(0, layout.PageCount - 1));

    /// <summary>单元中心点（相对内容区左上角）；越界槽位按网格钳制。</summary>
    public static Point SlotCenter(ExpandedLayout layout, int slotInPage)
    {
        int per = Math.Max(1, layout.PerPage);
        int slot = Math.Clamp(slotInPage, 0, per - 1);
        int column = slot % layout.Columns;
        int row = slot / layout.Columns;
        return new Point(
            layout.OriginX + (column + 0.5) * layout.CellWidth,
            layout.OriginY + (row + 0.5) * layout.CellHeight);
    }

    /// <summary>
    /// 把内容区内的点换算成当前页的槽位序号。
    /// 落在网格矩形之外返回 -1（拖动到标题/页脚/边缘时保持上一个落点）。
    /// </summary>
    public static int SlotFromPoint(ExpandedLayout layout, Point point)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y)) return -1;
        double x = point.X - layout.OriginX;
        double y = point.Y - layout.OriginY;
        if (x < 0 || y < 0 || x > layout.GridWidth || y > layout.GridHeight) return -1;

        int column = Math.Clamp((int)Math.Floor(x / Math.Max(1, layout.CellWidth)), 0, layout.Columns - 1);
        int row = Math.Clamp((int)Math.Floor(y / Math.Max(1, layout.CellHeight)), 0, layout.Rows - 1);
        return row * layout.Columns + column;
    }

    /// <summary>
    /// 拖动落点 → 目标索引。和卡片内排序同一条语义：图标最终停在被指向的那一格，
    /// 因此目标索引 = 页首偏移 + 槽位序号，再钳到合法范围。
    ///
    /// v1.13.0：page 可以不是当前页（跨页拖动），调用方传入“指针所在页”即可。
    /// </summary>
    public static int DropTargetIndex(ExpandedLayout layout, int page, int slotInPage, int itemCount)
    {
        if (itemCount <= 0) return -1;
        if (slotInPage < 0) return -1;
        int index = Math.Max(0, page) * Math.Max(1, layout.PerPage) + slotInPage;
        return Math.Clamp(index, 0, itemCount - 1);
    }

    /// <summary>
    /// v1.13.0 跨页拖动：指针横向越过网格边缘 <paramref name="band"/> 之后返回翻页方向。
    ///
    /// 为什么用“网格边缘”而不是“屏幕边缘”：网格是居中的，两侧天然留出呼吸区
    /// （GridDensity 1.45 ≈ 每侧 15% 宽），用户把图标拖到图标区左侧/右侧的空白里，
    /// 语义上就是“往那一页挪”，不需要把指针怼到屏幕最边上。
    /// 返回 -1 = 上一页，+1 = 下一页，0 = 不翻页。
    /// </summary>
    public static int PageFlipDirection(ExpandedLayout layout, double x, double band = 56)
    {
        if (!double.IsFinite(x)) return 0;
        double pad = Math.Max(0, band);
        if (x < layout.OriginX - pad) return -1;
        if (x > layout.OriginX + layout.GridWidth + pad) return 1;
        return 0;
    }

    /// <summary>
    /// 飞入动画的起始缩放：从卡片里的图标大小长到展开后的大小。
    /// 上限 1.0（不允许先放大再回缩），下限 0.08（防止极小卡片算出 0 比例导致不可见）。
    /// </summary>
    public static double StartScale(double cardIconSize, double iconSize)
    {
        if (!double.IsFinite(cardIconSize) || !double.IsFinite(iconSize) || iconSize <= 0) return 1;
        return Math.Clamp(Math.Max(0, cardIconSize) / iconSize, 0.08, 1.0);
    }

    /// <summary>
    /// 飞入动画的起始平移：让图标的**中心**从卡片里那个格子的中心出发。
    /// </summary>
    /// <param name="cardSlotCenter">该条目在卡片上所在格子的中心（屏幕 DIP）。</param>
    /// <param name="slotCenterInContent">它在展开网格里的目标中心（内容区坐标）。</param>
    public static Vector StartOffset(Point cardSlotCenter, Point slotCenterInContent)
    {
        if (!double.IsFinite(cardSlotCenter.X) || !double.IsFinite(cardSlotCenter.Y))
            return new Vector(0, 0);
        return new Vector(cardSlotCenter.X - slotCenterInContent.X, cardSlotCenter.Y - slotCenterInContent.Y);
    }

    /// <summary>
    /// 条目在卡片上所在格子的中心（屏幕 DIP）。
    /// 卡片几何固定为「两侧 PaddingSize 内边距 + 等分格子」，所以可由卡片矩形直接反推；
    /// 超出卡片可见大图标数量的条目（缩略区/溢出）统一从卡片中心出发。
    /// </summary>
    public static Point CardSlotCenter(Rect cardBounds, int columns, int index, int visibleLargeCount)
    {
        double centerX = cardBounds.Left + cardBounds.Width / 2;
        double centerY = cardBounds.Top + cardBounds.Height / 2;
        if (cardBounds.Width <= 0 || cardBounds.Height <= 0) return new Point(centerX, centerY);
        if (columns <= 0) return new Point(centerX, centerY);

        double inner = cardBounds.Width - CardMetrics.PaddingSize * 2;
        if (inner <= 0) return new Point(centerX, centerY);
        double cell = inner / columns;
        int safeIndex = Math.Clamp(index, 0, Math.Max(0, visibleLargeCount - 1));
        if (index < 0 || index >= visibleLargeCount) return new Point(centerX, centerY);

        int column = safeIndex % columns;
        int row = safeIndex / columns;
        return new Point(
            cardBounds.Left + CardMetrics.PaddingSize + (column + 0.5) * cell,
            cardBounds.Top + CardMetrics.PaddingSize + (row + 0.5) * cell);
    }
}
