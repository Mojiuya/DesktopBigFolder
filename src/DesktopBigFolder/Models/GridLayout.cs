// 文件：src\DesktopBigFolder\Models\GridLayout.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

namespace DesktopBigFolder.Models;

/// <summary>网格单元类型。</summary>
public enum GridCellKind
{
    /// <summary>普通大图标格。</summary>
    Large,
    /// <summary>右下角缩略区（仅 M&gt;N 时出现）。</summary>
    ThumbnailGroup,
    /// <summary>留空格，不画占位、不压缩。</summary>
    Empty
}

/// <summary>
/// 一个 B1 网格单元。ItemIndex / ThumbnailIndices 均为 0 基索引；
/// 对外文档中的编号是 1 基，实现时统一减 1。
/// </summary>
public sealed record GridCell(
    int CellIndex,
    GridCellKind Kind,
    int? ItemIndex,
    IReadOnlyList<int> ThumbnailIndices);

/// <summary>B1 布局计算结果。</summary>
public sealed record GridLayoutResult(
    int Rows,
    int Columns,
    int TotalCells,
    IReadOnlyList<GridCell> Cells,
    int VisibleLargeCount,
    int ThumbnailItemCount,
    bool HasOverflow);

/// <summary>
/// B1 显示规则唯一实现。所有卡片、展开面板和自测都必须调用这里，禁止各 UI 自己另写一套。
///
/// 规则：
/// 1. N = R × C，M = 图标数，编号按行优先 1..M；
/// 2. M ≤ N：前 M 格放大图标，其余留空；
/// 3. M &gt; N：前 N−1 格放大图标，第 N 格（右下角）变 2×2 缩略区，
///    显示编号 N..N+3 的前 4 个；不足 4 个按实际显示，其余小格留空；
/// 4. 缩略区只是“还有更多”指示，不承担启动。
/// </summary>
public static class GridLayoutCalculator
{
    public const int MinRows = 1;
    public const int MaxRows = 6;
    public const int MinColumns = 1;
    public const int MaxColumns = 6;
    /// <summary>
    /// 缩略区最多显示的小图标数。保持 4 个（2×2，v1.13.5 确认不扩容）——
    /// 1.13.4 曾扩到 9，但用户反馈要回到 4 个：真正的缺陷不是数量，
    /// 而是缩略小图标的圆角被裁成直角（见 BigFolderCard.CreateThumbnailGroup）。
    /// </summary>
    public const int ThumbnailCapacity = 4;

    /// <summary>
    /// 计算布局。参数非法时抛出异常，避免静默产生错误界面；
    /// 配置加载路径会先调用 <see cref="BigFolderModel.Normalize"/> 做范围收敛。
    /// </summary>
    public static GridLayoutResult Calculate(int rows, int columns, int itemCount)
    {
        if (rows is < MinRows or > MaxRows)
            throw new ArgumentOutOfRangeException(nameof(rows), rows, "行数必须在 1..6。");
        if (columns is < MinColumns or > MaxColumns)
            throw new ArgumentOutOfRangeException(nameof(columns), columns, "列数必须在 1..6。");
        if (rows * columns < 2)
            throw new ArgumentOutOfRangeException(nameof(rows), "1×1 不在允许范围。");
        if (itemCount < 0)
            throw new ArgumentOutOfRangeException(nameof(itemCount), itemCount, "图标数不能为负。");

        int total = rows * columns;
        var cells = new List<GridCell>(total);
        bool overflow = itemCount > total;

        if (!overflow)
        {
            // M ≤ N：顺序填 M 个大图标，其余明确留空。
            for (int i = 0; i < total; i++)
            {
                if (i < itemCount)
                    cells.Add(new GridCell(i, GridCellKind.Large, i, Array.Empty<int>()));
                else
                    cells.Add(new GridCell(i, GridCellKind.Empty, null, Array.Empty<int>()));
            }

            return new GridLayoutResult(rows, columns, total, cells, itemCount, 0, false);
        }

        // M > N：前 N−1 个大图标。
        for (int i = 0; i < total - 1; i++)
            cells.Add(new GridCell(i, GridCellKind.Large, i, Array.Empty<int>()));

        // 第 N 格：编号 N..N+3（0 基 N−1..N+2），最多 4 个。
        int firstThumb = total - 1;
        int thumbCount = Math.Min(ThumbnailCapacity, itemCount - firstThumb);
        var thumbIndices = new List<int>(thumbCount);
        for (int i = 0; i < thumbCount; i++)
            thumbIndices.Add(firstThumb + i);

        cells.Add(new GridCell(total - 1, GridCellKind.ThumbnailGroup, null, thumbIndices));

        return new GridLayoutResult(
            rows,
            columns,
            total,
            cells,
            total - 1,
            thumbCount,
            true);
    }

    /// <summary>
    /// 把“图标被拖到的格子编号”换算成条目目标索引（v1.6.0 拖动排序）。
    /// 大图标格 → 该格原本的条目编号；缩略区 → 大图标区的末尾（溢出区开头）；
    /// 空格子 → 该格编号。返回值可能超出条目范围，调用方需按 Items.Count 钳制。
    /// 与 B1 的编号规则同源，避免卡片里再写一套。
    /// </summary>
    public static int DropTargetIndex(GridLayoutResult layout, int cellIndex)
    {
        if (layout is null || cellIndex < 0 || cellIndex >= layout.TotalCells) return -1;
        foreach (var cell in layout.Cells)
        {
            if (cell.CellIndex != cellIndex) continue;
            return cell.Kind switch
            {
                GridCellKind.Large when cell.ItemIndex is int index => index,
                GridCellKind.ThumbnailGroup => layout.VisibleLargeCount,
                _ => cellIndex
            };
        }
        return -1;
    }

    /// <summary>
    /// 缩略区的行列形状（v1.13.0 按实际条数）。
    ///
    /// 旧实现固定画 2×2 的四个小格，缺的格子仍然画出来，于是屏幕上会留下
    /// 「空心方框」。现在按实际条数决定形状：
    /// 1 → 1×1，2 → 1×2，3–4 → 2×2（v1.13.5 回到 4 个上限，不再向 3×3 扩）。
    /// 返回 (0,0) 表示没有可显示的条目，调用方应直接不创建缩略区。
    /// </summary>
    public static (int Rows, int Columns) ThumbnailGridShape(int thumbnailCount)
    {
        int count = Math.Clamp(thumbnailCount, 0, ThumbnailCapacity);
        return count switch
        {
            0 => (0, 0),
            1 => (1, 1),
            2 => (1, 2),
            _ => (2, 2)
        };
    }

    /// <summary>
    /// 缩略小图标的边长（v1.13.4）。
    ///
    /// 形状为 (rows, columns) 的小图标要均分一个图标脚位：
    /// 图标边 =（脚位 − (格数−1)×缝隙）/ 格数，行、列两个方向取小者。
    /// 只有 1 个条目时给 0.62 倍的“单独放大”待遇（v1.13.2 引入，保留）。
    /// 最小 8，避免极端小卡片下图标消失。
    /// </summary>
    public static double ThumbnailIconSize(double iconSize, int rows, int columns, double gap, int count)
    {
        if (iconSize <= 0 || rows <= 0 || columns <= 0) return 8;
        double size = count == 1
            ? iconSize * 0.62
            : Math.Min(
                (iconSize - (columns - 1) * gap) / columns,
                (iconSize - (rows - 1) * gap) / rows);
        return Math.Max(8, size);
    }

    /// <summary>
    /// 缩略区的完整几何（v1.14.1）：小图标边长 + 外框宽高。
    ///
    /// 关键约束：<c>Width = columns×icon + (columns−1)×gap</c>（高度同理）。
    /// 旧实现每列都是「图标 + 缝隙」，n 列比可见内容多出一个末端缝隙，
    /// 多出来的 3 px 溢出外框后被裁掉——屏幕上就是缩略图标右下被切成直角。
    /// 外框、Grid、列宽现在都由这里给值，盒内零溢出，不可能再被裁。
    /// </summary>
    public static (double Icon, double Width, double Height) ThumbnailLayout(
        double iconSize, int rows, int columns, double gap, int count)
    {
        if (iconSize <= 0 || rows <= 0 || columns <= 0) return (8, 0, 0);
        double icon = ThumbnailIconSize(iconSize, rows, columns, gap, count);
        return (icon,
            columns * icon + (columns - 1) * gap,
            rows * icon + (rows - 1) * gap);
    }

    /// <summary>
    /// 图标格（以及盖在格上的高亮块、落点框）的统一圆角。
    ///
    /// v1.16.1：以前三处各写一套（图标瓦片 max(8, 0.55×圆角)、缩略区 min(圆角, 半边长)、
    /// 落点框又抄了一遍），结果缩略区的高亮块和普通图标差一大圈。现在只留这一个来源：
    /// 0.55 倍卡片圆角，最小 8 —— 与 <c>IconTile</c> 的瓦片完全一致，
    /// 卡片圆角改大改小、缩略区与普通图标都同步。
    /// </summary>
    public static double TileCornerRadius(double cornerRadius)
    {
        if (!double.IsFinite(cornerRadius) || cornerRadius <= 0) return 8;
        return Math.Max(8, cornerRadius * 0.55);
    }

    /// <summary>
    /// 根据鼠标拖拽的像素增量推导行列数，供 C1 尺寸调整使用。
    /// 以起始单元格步长为基准，至少保证总格数 ≥ 2，最大 6×6。
    /// </summary>
    public static (int Rows, int Columns) DeriveSize(
        int startRows,
        int startColumns,
        double deltaX,
        double deltaY,
        double cellStride,
        bool resizeHorizontal,
        bool resizeVertical)
    {
        cellStride = Math.Max(24, cellStride);
        int cols = startColumns;
        int rows = startRows;
        if (resizeHorizontal)
            cols = Math.Clamp(startColumns + (int)Math.Round(deltaX / cellStride), MinColumns, MaxColumns);
        if (resizeVertical)
            rows = Math.Clamp(startRows + (int)Math.Round(deltaY / cellStride), MinRows, MaxRows);

        if (rows * cols < 2)
        {
            // 1×1 非法：按主要拖拽方向扩成 1×2 或 2×1。
            if (Math.Abs(deltaX) >= Math.Abs(deltaY) || !resizeVertical)
                cols = 2;
            else
                rows = 2;
        }

        return (rows, cols);
    }
}
