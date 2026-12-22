// 文件：src\DesktopBigFolder\Services\SelfTestRunner.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Controls;
using DesktopBigFolder.Models;
using DesktopBigFolder.Views;

namespace DesktopBigFolder.Services;

/// <summary>
/// 无 UI 的自测入口（--selftest）。用于构建流水线验证 B1 边界、
/// C4 尺寸约束、路径安全校验，以及 A3“只引用不修改源文件”的哈希自检。
/// </summary>
internal static class SelfTestRunner
{
    public static int Run(string logPath)
    {
        var lines = new List<string>();
        int failures = 0;

        void Check(string name, bool condition, string detail = "")
        {
            lines.Add($"{(condition ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  " + detail : "")}");
            if (!condition) failures++;
        }

        // v1.18.0：取底色画刷里最大的 alpha（纯色是 SolidColorBrush，底色是 LinearGradientBrush）。
        static int MaxAlpha(Brush brush) => brush switch
        {
            SolidColorBrush solid => solid.Color.A,
            LinearGradientBrush gradient => gradient.GradientStops.Count == 0
                ? 0
                : gradient.GradientStops.Max(stop => (int)stop.Color.A),
            _ => 0
        };

        try
        {
            // ---- B1：M ≤ N ----
            var l0 = GridLayoutCalculator.Calculate(3, 3, 0);
            Check("3x3 M=0 空网格", l0.Cells.Count == 9 && l0.Cells.All(c => c.Kind == GridCellKind.Empty));
            var l8 = GridLayoutCalculator.Calculate(3, 3, 8);
            Check("3x3 M=8 前8大图标+末格留空", l8.VisibleLargeCount == 8 && l8.Cells[8].Kind == GridCellKind.Empty);
            var l9 = GridLayoutCalculator.Calculate(3, 3, 9);
            Check("3x3 M=9 九个大图标无缩略", l9.VisibleLargeCount == 9 && !l9.HasOverflow);

            // ---- B1：M > N ----
            var l10 = GridLayoutCalculator.Calculate(3, 3, 10);
            Check("3x3 M=10 前8大+缩略2", l10.VisibleLargeCount == 8 && l10.ThumbnailItemCount == 2 &&
                                           l10.Cells[8].ThumbnailIndices.SequenceEqual(new[] { 8, 9 }));
            var l12 = GridLayoutCalculator.Calculate(3, 3, 12);
            Check("3x3 M=12 前8大+缩略4", l12.VisibleLargeCount == 8 && l12.ThumbnailItemCount == 4 &&
                                           l12.Cells[8].ThumbnailIndices.SequenceEqual(new[] { 8, 9, 10, 11 }));
            var l13 = GridLayoutCalculator.Calculate(3, 3, 13);
            Check("3x3 M=13 缩略仍为4且显示溢出", l13.ThumbnailItemCount == 4 && l13.HasOverflow);
            // v1.13.5：缩略区确认保持 4 个（1.13.4 曾扩到 9，按用户要求回退；
            // 真正的缺陷是小图标圆角被裁成直角，见 CreateThumbnailGroup 的盒尺寸修正）。
            var l20 = GridLayoutCalculator.Calculate(3, 3, 20);
            Check("v13.5 3x3 M=20 前8大+缩略4", l20.VisibleLargeCount == 8 && l20.ThumbnailItemCount == 4 &&
                                           l20.Cells[8].ThumbnailIndices.SequenceEqual(new[] { 8, 9, 10, 11 }));

            // ---- 1×2 / 2×1 边界 ----
            var l12a = GridLayoutCalculator.Calculate(1, 2, 1);
            Check("1x2 M=1 一大+空格", l12a.VisibleLargeCount == 1 && l12a.Cells[1].Kind == GridCellKind.Empty);
            var l12b = GridLayoutCalculator.Calculate(1, 2, 2);
            Check("1x2 M=2 两大无缩略", l12b.VisibleLargeCount == 2 && !l12b.HasOverflow);
            var l12c = GridLayoutCalculator.Calculate(1, 2, 3);
            Check("1x2 M=3 一大+缩略2", l12c.VisibleLargeCount == 1 && l12c.ThumbnailItemCount == 2 &&
                                           l12c.Cells[1].ThumbnailIndices.SequenceEqual(new[] { 1, 2 }));
            var l21 = GridLayoutCalculator.Calculate(2, 1, 3);
            Check("2x1 M=3 一大+缩略2", l21.VisibleLargeCount == 1 && l21.ThumbnailItemCount == 2);

            // ---- 6×6 边界 ----
            var l36 = GridLayoutCalculator.Calculate(6, 6, 36);
            Check("6x6 M=36 全部大图标", l36.VisibleLargeCount == 36 && !l36.HasOverflow);
            var l40 = GridLayoutCalculator.Calculate(6, 6, 40);
            Check("6x6 M=40 前35大+末格缩略4", l40.VisibleLargeCount == 35 && l40.ThumbnailItemCount == 4 &&
                                                 l40.Cells[35].ThumbnailIndices.SequenceEqual(new[] { 35, 36, 37, 38 }));

            // ---- 行优先编号 ----
            bool rowMajor = true;
            int expected = 0;
            foreach (var cell in l40.Cells)
            {
                if (cell.Kind != GridCellKind.Large) continue;
                if (cell.ItemIndex != expected++) { rowMajor = false; break; }
            }
            Check("行优先顺序 1..N-1", rowMajor);

            // ---- 1×1 必须被拒绝 ----
            bool rejected = false;
            try { GridLayoutCalculator.Calculate(1, 1, 0); }
            catch (ArgumentOutOfRangeException) { rejected = true; }
            Check("1x1 被拒绝", rejected);

            var derived = GridLayoutCalculator.DeriveSize(1, 1, 20, 0, 100, true, true);
            Check("拖拽 1x1 自动扩为 1x2", derived.Rows * derived.Columns >= 2);

            // ---- C4 尺寸约束 ----
            var metrics3 = CardMetrics.Calculate(3, 3, new System.Windows.Rect(0, 0, 1920, 1040), false);
            Check("C4 缩略小图标≤大图标50%", metrics3.ThumbnailSize <= metrics3.IconSize * 0.5 + 0.01);
            Check("C4 缩略组不越出末格", metrics3.ThumbnailSize * 2 + 3 <= metrics3.CellSize - 6);
            var metrics6 = CardMetrics.Calculate(6, 6, new System.Windows.Rect(0, 0, 1366, 728), false);
            Check("6x6 在1366×768可用区不溢出", metrics6.CardWidth <= 1366 && metrics6.CardHeight <= 728);

            // ---- v10：不同行列组合的圆角统一（以 3×3 为基准）----
            var metrics2x2 = CardMetrics.Calculate(2, 2, new System.Windows.Rect(0, 0, 1920, 1040), false);
            var metrics1x2 = CardMetrics.Calculate(1, 2, new System.Windows.Rect(0, 0, 1920, 1040), false);
            var metrics6x6Big = CardMetrics.Calculate(6, 6, new System.Windows.Rect(0, 0, 1920, 1040), false);
            Check("v10 3×3 圆角等于标准常量",
                Math.Abs(metrics3.CornerRadius - CardMetrics.StandardCornerRadius) < 0.01,
                $"3×3={metrics3.CornerRadius:0.00}");
            // 圆角是全局常量，不受行列影响；唯一的例外是“短边太小的卡片”，
            // 会被钳到短边的 45% 以避免两头半圆的退化形状（1×2 就是这种情况）。
            Check("v10 所有行列组合圆角一致",
                Math.Abs(metrics2x2.CornerRadius - metrics3.CornerRadius) < 0.01 &&
                Math.Abs(metrics6.CornerRadius - metrics3.CornerRadius) < 0.01 &&
                Math.Abs(metrics6x6Big.CornerRadius - metrics3.CornerRadius) < 0.01,
                $"2×2={metrics2x2.CornerRadius:0.00}, 6×6={metrics6x6Big.CornerRadius:0.00}");
            Check("v10 圆角不超过短边一半（不退化）",
                metrics1x2.CornerRadius <= Math.Min(metrics1x2.CardWidth, metrics1x2.CardHeight) / 2 + 0.01,
                $"1×2={metrics1x2.CornerRadius:0.00}");

            // ---- v13：网格对齐（边距 = 半间距；卡片宽高正好容纳网格，描边不吃布局）----
            bool gridFits = true;
            string gridDetail = string.Empty;
            foreach (int rows in new[] { 1, 2, 3, 4, 6 })
            {
                foreach (int cols in new[] { 1, 2, 3, 4, 6 })
                {
                    if (rows * cols < 2) continue;
                    var m = CardMetrics.Calculate(rows, cols, new System.Windows.Rect(0, 0, 1920, 1040), false);
                    double expectWidth = cols * m.CellSize + 2 * m.Padding;
                    double expectHeight = rows * m.CellSize + 2 * m.Padding;
                    if (Math.Abs(m.CardWidth - expectWidth) > 0.01 || Math.Abs(m.CardHeight - expectHeight) > 0.01)
                    {
                        gridFits = false;
                        gridDetail = $"{rows}×{cols}: {m.CardWidth:0.#}/{expectWidth:0.#} × {m.CardHeight:0.#}/{expectHeight:0.#}";
                        break;
                    }
                }
                if (!gridFits) break;
            }
            Check("v13 卡片宽高正好容纳网格（1px 描边不占布局）", gridFits, gridDetail);
            Check("v13 边距 = 行距/列距的一半（统一 12 DIP 节奏）",
                Math.Abs(metrics3.Padding - metrics3.Gap / 2) < 0.01,
                $"padding={metrics3.Padding:0.#}, gap={metrics3.Gap:0.#}");
            // v1.13.2：缩略区不再有外框与内衬，2×2 小图标 + 缝隙正好铺满一个图标脚位。
            Check("v13.2 缩略区 2×2 铺满图标脚位",
                Math.Abs(metrics3.ThumbnailSize * 2 + CardMetrics.ThumbnailGap - metrics3.IconSize) < 0.01,
                $"2×{metrics3.ThumbnailSize:0.#}+{CardMetrics.ThumbnailGap} vs {metrics3.IconSize:0.#}");

            // ---- v13：缩略区形状按实际条数（不足容量不再画空框）----
            // v1.13.5：确认保持 4 个上限（1×1 / 1×2 / 2×2），不向 3×3 扩。
            Check("v13 缩略区形状 1/2/3/4 条",
                GridLayoutCalculator.ThumbnailGridShape(1) == (1, 1) &&
                GridLayoutCalculator.ThumbnailGridShape(2) == (1, 2) &&
                GridLayoutCalculator.ThumbnailGridShape(3) == (2, 2) &&
                GridLayoutCalculator.ThumbnailGridShape(4) == (2, 2),
                $"{GridLayoutCalculator.ThumbnailGridShape(1)}, {GridLayoutCalculator.ThumbnailGridShape(2)}, " +
                $"{GridLayoutCalculator.ThumbnailGridShape(3)}");
            Check("v13 没有缩略条目时返回 0 行（不画任何格子）",
                GridLayoutCalculator.ThumbnailGridShape(0) == (0, 0));
            Check("v13.5 缩略容量仍为 4", GridLayoutCalculator.ThumbnailCapacity == 4);
            // v1.13.5：小图标按行列数均分脚位——2×2 仍是 26.5，单条目走 0.62 放大。
            double t22 = GridLayoutCalculator.ThumbnailIconSize(metrics3.IconSize, 2, 2, CardMetrics.ThumbnailGap, 4);
            Check("v13.5 缩略 2×2 尺寸不变（26.5）",
                Math.Abs(t22 - metrics3.ThumbnailSize) < 0.01, $"{t22:0.##}");
            Check("v13.5 单条目缩略 0.62 格",
                Math.Abs(GridLayoutCalculator.ThumbnailIconSize(metrics3.IconSize, 1, 1, CardMetrics.ThumbnailGap, 1)
                         - metrics3.IconSize * 0.62) < 0.01);

            // ---- F2：30pt 上限、两处菜单共用选项、pt→DIP 换算 ----
            Check("F2 字号上限为30pt", Math.Abs(NameStyle.MaxFontSize - 30) < 0.01);
            Check("F2 字号选项包含30pt", NameStyle.FontSizeChoices.Contains(30));
            Check("F2 31pt 被钳制到30pt", Math.Abs(NameStyle.Clamp(31) - 30) < 0.01);
            Check("F2 8pt 被钳制到9pt", Math.Abs(NameStyle.Clamp(8) - 9) < 0.01);
            Check("F2 30pt→40DIP", Math.Abs(NameStyle.ToDips(30) - 40) < 0.01);
            var metrics30 = CardMetrics.Calculate(3, 3, new System.Windows.Rect(0, 0, 1920, 1040), true, 30);
            var metrics13 = CardMetrics.Calculate(3, 3, new System.Windows.Rect(0, 0, 1920, 1040), true, 13);
            Check("F2 30pt 名字行同步增高", metrics30.WindowHeight > metrics13.WindowHeight + 10);

            // ---- N1：吸附、阈值、Alt 关闭、工作区钳制 ----
            var area = new System.Windows.Rect(0, 0, 1000, 800);
            var moving = new System.Windows.Rect(300, 300, 200, 200);
            var other = new System.Windows.Rect(502, 100, 200, 200);
            var snapped = SnapCalculator.Snap(moving, new[] { other }, area, false);
            Check("N1 右边缘吸附到其他卡片左边", Math.Abs(snapped.X - 302) < 0.01 && snapped.VerticalGuide is not null);
            var noSnap = SnapCalculator.Snap(moving, new[] { other }, area, true);
            Check("N1 Alt 临时关闭吸附", Math.Abs(noSnap.X - 300) < 0.01);
            var outside = SnapCalculator.Snap(new System.Windows.Rect(-50, 900, 200, 200), Array.Empty<System.Windows.Rect>(), area, false);
            Check("N1 拖出工作区被钳制", outside.X >= 16 && outside.Y <= 800 - 200 - 16 + 0.01);

            // ---- N2/N3：新增配置默认值与枚举 ----
            var themeConfig = new AppConfig();
            Check("N2 默认浅色主题", themeConfig.CardTheme == CardTheme.Light);
            Check("N3 默认开启阴影", themeConfig.ShowShadow);
            themeConfig.NameFontSize = 31;
            ConfigService.Normalize(themeConfig);
            Check("F2 配置加载钳制31pt", Math.Abs(themeConfig.NameFontSize - 30) < 0.01);

            // ---- v11：全屏展开网格布局（参考视频的“散开到宽松网格 + 页码点”）----
            // 宽屏：列数封顶 6，单元宽度受 MaxCellWidth 约束，避免图标之间散得太开。
            var wide = ExpandedLayoutCalculator.Calculate(new System.Windows.Size(1728, 814), 12);
            Check("v11 1920 屏取 6 列", wide.Columns == 6, $"columns={wide.Columns}");
            // 超宽屏（3440）不能还挤在 6 列里，否则图标相对屏幕过小。
            var ultra = ExpandedLayoutCalculator.Calculate(new System.Windows.Size(3248, 1166), 12);
            Check("v11 超宽屏取 8 列且不超上限",
                ultra.Columns == ExpandedLayoutCalculator.MaxColumns, $"columns={ultra.Columns}");
            Check("v11 网格宽度约占内容区的 60%–75%",
                wide.GridWidth / 1728 is > 0.55 and < 0.80,
                $"{wide.GridWidth / 1728:P0}");
            Check("v11 单元宽度不超过上限",
                wide.CellWidth <= ExpandedLayoutCalculator.MaxCellWidth + 0.01, $"cell={wide.CellWidth:0.0}");
            Check("v11 12 个条目只占 2 行（不撑满空行）", wide.Rows == 2, $"rows={wide.Rows}");
            Check("v11 12 个条目一页放得下", wide.PageCount == 1 && wide.PerPage == 12);

            // 窄屏：退化为手机式的 3 列。
            var narrow = ExpandedLayoutCalculator.Calculate(new System.Windows.Size(480, 720), 12);
            Check("v11 窄屏退化为 3 列", narrow.Columns == 3, $"columns={narrow.Columns}");

            // 条目多于一页：页数 = ceil(总数 / 每页)，且每页数量与声明一致。
            var many = ExpandedLayoutCalculator.Calculate(new System.Windows.Size(1728, 814), 40);
            Check("v11 多条目自动分页",
                many.PageCount == (int)Math.Ceiling(40.0 / many.PerPage) && many.PageCount > 1,
                $"perPage={many.PerPage}, pages={many.PageCount}");

            // 空目录：仍然返回 1 页，避免除零与空白页。
            var empty = ExpandedLayoutCalculator.Calculate(new System.Windows.Size(1728, 814), 0);
            Check("v11 空目录只有 1 页", empty.PageCount == 1 && empty.PerPage >= 1);

            // 槽位坐标：第一格在左上、最后一格在右下，且整体不越出内容区。
            var firstSlot = ExpandedLayoutCalculator.SlotCenter(wide, 0);
            var lastSlot = ExpandedLayoutCalculator.SlotCenter(wide, wide.PerPage - 1);
            Check("v11 首格在左上",
                firstSlot.X > wide.OriginX && firstSlot.Y > wide.OriginY &&
                firstSlot.X < wide.OriginX + wide.CellWidth, firstSlot.ToString());
            Check("v11 末格在右下",
                lastSlot.X > wide.OriginX + wide.GridWidth - wide.CellWidth &&
                lastSlot.Y > wide.OriginY + wide.GridHeight - wide.CellHeight, lastSlot.ToString());
            Check("v11 网格不越出内容区",
                wide.OriginX >= -0.01 && wide.OriginY >= -0.01 &&
                wide.OriginX + wide.GridWidth <= 1728.01 &&
                wide.OriginY + wide.GridHeight <= 814.01);

            // 落点 → 槽位：格子中心必须能反解回同一个槽位序号。
            bool roundtrip = true;
            for (int slot = 0; slot < Math.Min(wide.PerPage, 12); slot++)
            {
                if (ExpandedLayoutCalculator.SlotFromPoint(wide, ExpandedLayoutCalculator.SlotCenter(wide, slot)) != slot)
                {
                    roundtrip = false;
                    break;
                }
            }
            Check("v11 落点反解与槽位一致", roundtrip);
            Check("v11 网格外的落点返回 -1",
                ExpandedLayoutCalculator.SlotFromPoint(wide, new System.Windows.Point(-40, -40)) == -1 &&
                ExpandedLayoutCalculator.SlotFromPoint(wide, new System.Windows.Point(5000, 5000)) == -1);

            // 翻页后的目标索引必须带上页首偏移，否则第 2 页的拖动会排到第 1 页去。
            var paged = ExpandedLayoutCalculator.Calculate(new System.Windows.Size(1728, 814), 40);
            int secondPageSlot0 = ExpandedLayoutCalculator.DropTargetIndex(paged, 1, 0, 40);
            Check("v11 第二页落点带页首偏移",
                secondPageSlot0 == Math.Min(39, paged.PerPage), $"target={secondPageSlot0}");
            Check("v11 越界条目数返回 -1",
                ExpandedLayoutCalculator.DropTargetIndex(paged, 0, 0, 0) == -1);

            // ---- v13：跨页拖动（网格左右两侧的“翻页带”）----
            const double band = 56;
            double gridRight = paged.OriginX + paged.GridWidth;
            Check("v13 网格左侧带 = 上一页",
                ExpandedLayoutCalculator.PageFlipDirection(paged, paged.OriginX - band - 10, band) == -1,
                $"{paged.OriginX:0.#}");
            Check("v13 网格右侧带 = 下一页",
                ExpandedLayoutCalculator.PageFlipDirection(paged, gridRight + band + 10, band) == 1,
                $"{gridRight:0.#}");
            Check("v13 网格内不翻页",
                ExpandedLayoutCalculator.PageFlipDirection(paged, paged.OriginX + paged.GridWidth / 2, band) == 0);
            Check("v13 网格边缘外一点（未进翻页带）不翻页",
                ExpandedLayoutCalculator.PageFlipDirection(paged, paged.OriginX - 8, band) == 0);
            Check("v13 非法坐标不翻页",
                ExpandedLayoutCalculator.PageFlipDirection(paged, double.NaN, band) == 0);

            // 飞入起点：缩放不超过 100%（不出现“先放大再回缩”），且不会缩到看不见。
            Check("v11 飞入起点缩放不超过 1",
                ExpandedLayoutCalculator.StartScale(120, 120) <= 1.0 + 1e-9);
            Check("v11 极小卡片飞入缩放有下限",
                ExpandedLayoutCalculator.StartScale(1, 200) >= 0.07);
            // 起点平移让“瓦片中心 = 卡片里那一格的中心”。
            var flight = ExpandedLayoutCalculator.StartOffset(new System.Windows.Point(100, 200),
                new System.Windows.Point(700, 400));
            Check("v11 飞入起点等于卡片格中心",
                Math.Abs(700 + flight.X - 100) < 0.01 && Math.Abs(400 + flight.Y - 200) < 0.01);
            // 卡片格中心换算：第一格在卡片左上角内边距中心。
            // v13：卡片尺寸不再写死 316，改为按 CardMetrics 推导——内边距/格间距调整后这条断言依然成立。
            var cardMetrics = CardMetrics.Calculate(3, 3, new System.Windows.Rect(0, 0, 1920, 1040), false);
            var cardRect = new System.Windows.Rect(100, 100, cardMetrics.CardWidth, cardMetrics.CardHeight);
            var cellCenter = ExpandedLayoutCalculator.CardSlotCenter(cardRect, 3, 0, 9);
            double expectFirstCell = 100 + CardMetrics.PaddingSize + cardMetrics.CellSize / 2;
            Check("v11 卡片首格中心在左上内侧",
                Math.Abs(cellCenter.X - expectFirstCell) < 0.01 &&
                Math.Abs(cellCenter.Y - expectFirstCell) < 0.01,
                $"{cellCenter} vs {expectFirstCell:0.##}");
            var overflowCenter = ExpandedLayoutCalculator.CardSlotCenter(cardRect, 3, 20, 9);
            double expectCenter = 100 + cardMetrics.CardWidth / 2;
            Check("v11 溢出条目从卡片中心出发",
                Math.Abs(overflowCenter.X - expectCenter) < 0.01 &&
                Math.Abs(overflowCenter.Y - expectCenter) < 0.01,
                $"{overflowCenter} vs {expectCenter:0.##}");

            // ---- v12.2：皮肤已移除，只剩一套“大文件夹”标准圆角 ----
            var std3 = CardMetrics.Calculate(3, 3, new System.Windows.Rect(0, 0, 1920, 1040), false);
            var std2 = CardMetrics.Calculate(2, 2, new System.Windows.Rect(0, 0, 1920, 1040), false);
            var stdHalf = CardMetrics.Calculate(3, 3, new System.Windows.Rect(0, 0, 1920, 1040), false, 13, 0.5);
            var stdZero = CardMetrics.Calculate(3, 3, new System.Windows.Rect(0, 0, 1920, 1040), false, 13, 0);
            Check("v12.2 标准圆角为 60 DIP",
                Math.Abs(std3.CornerRadius - 60) < 0.01, $"{std3.CornerRadius:0.00}");
            Check("v12.2 圆角与行列无关（2×2 与 3×3 相同）",
                Math.Abs(std3.CornerRadius - std2.CornerRadius) < 0.01,
                $"{std3.CornerRadius:0.00} vs {std2.CornerRadius:0.00}");
            Check("v12.2 圆角滑块 0.5 → 30 DIP",
                Math.Abs(stdHalf.CornerRadius - 30) < 0.01, $"{stdHalf.CornerRadius:0.00}");
            Check("v12.2 圆角滑块 0 → 直角", Math.Abs(stdZero.CornerRadius) < 0.01);

            // ---- v10：卡片互斥（不允许重叠）----
            var placeBounds = new System.Windows.Rect(16, 16, 968, 768);
            var seat = new System.Windows.Rect(100, 100, 300, 200);
            // 仅边贴边不算重叠：两张卡片可以整齐排成一行。
            Check("互斥 相邻不重叠",
                !CardOverlapResolver.Overlaps(new System.Windows.Rect(0, 0, 100, 100),
                    new System.Windows.Rect(100, 0, 100, 100)));
            Check("互斥 相交即重叠",
                CardOverlapResolver.Overlaps(new System.Windows.Rect(0, 0, 100, 100),
                    new System.Windows.Rect(99, 0, 100, 100)));
            // 压到邻居 → 沿最小位移方向推开（这里向下推 180 最小）。
            var nudged = CardOverlapResolver.Resolve(
                new System.Windows.Rect(150, 120, 300, 200), new[] { seat }, placeBounds);
            Check("互斥 重叠时被推开且不重叠",
                !CardOverlapResolver.Overlaps(nudged, seat), nudged.ToString());
            Check("互斥 位移取最小方向",
                Math.Abs(nudged.X - 150) < 0.01 && Math.Abs(nudged.Y - 300) < 0.01, nudged.ToString());
            // 本来不重叠 → 位置完全不变（不得无故挪动用户摆好的卡片）。
            var untouched = CardOverlapResolver.Resolve(
                new System.Windows.Rect(600, 500, 300, 200), new[] { seat }, placeBounds);
            Check("互斥 不重叠时保持原位",
                Math.Abs(untouched.X - 600) < 0.01 && Math.Abs(untouched.Y - 500) < 0.01);
            // 越界必须钳制回工作区。
            var outsideRect = CardOverlapResolver.Resolve(
                new System.Windows.Rect(-200, 2000, 300, 200), Array.Empty<System.Windows.Rect>(), placeBounds);
            Check("互斥 越界被钳制回工作区",
                outsideRect.Left >= placeBounds.Left && outsideRect.Top >= placeBounds.Top &&
                outsideRect.Right <= placeBounds.Right + 0.01 &&
                outsideRect.Bottom <= placeBounds.Bottom + 0.01, outsideRect.ToString());
            // 被多张卡片围住时不得死循环，也必须返回结果。
            var surround = new[]
            {
                new System.Windows.Rect(0, 0, 400, 300),
                new System.Windows.Rect(0, 300, 400, 300),
                new System.Windows.Rect(400, 0, 400, 300)
            };
            var crowded = CardOverlapResolver.Resolve(
                new System.Windows.Rect(50, 50, 200, 150), surround, placeBounds);
            Check("互斥 多卡片围困也能返回结果", crowded.Width > 0 && double.IsFinite(crowded.X));

            // ---- v10：拖动排序的落点换算（与大图标编号同源）----
            var orderLayout = GridLayoutCalculator.Calculate(3, 3, 12);
            Check("排序 落在大图标格取该格编号",
                GridLayoutCalculator.DropTargetIndex(orderLayout, 4) == 4);
            Check("排序 落在缩略区排到大图标区末尾",
                GridLayoutCalculator.DropTargetIndex(orderLayout, 8) == orderLayout.VisibleLargeCount);
            Check("排序 越界格返回 -1",
                GridLayoutCalculator.DropTargetIndex(orderLayout, 9) == -1);
            var sparseLayout = GridLayoutCalculator.Calculate(2, 2, 2);
            Check("排序 落在空格子按格号插入",
                GridLayoutCalculator.DropTargetIndex(sparseLayout, 3) == 3);

            // ---- v9：重定向启动票券（修复“装完勾选启动却弹出文档文件夹”）----
            // 背景：原实现把 --relaunched-standard 传给 explorer.exe，explorer 解析失败后
            // 退回打开“文档”。现在改为 explorer 只收 exe 路径，标记走一次性票券文件。
            var ticketDir = Path.Combine(Path.GetTempPath(), "dbf-ticket-" + Guid.NewGuid().ToString("N"));
            var ticketFile = RelaunchTicket.PathFor(ticketDir);
            try
            {
                Check("重定向票券 不存在的票券返回 false",
                    !RelaunchTicket.Consume(ticketFile, DateTime.UtcNow, out _));

                Check("重定向票券 写入成功", RelaunchTicket.Issue(ticketFile, 4242));
                Check("重定向票券 有效期内生效且带出旧进程号",
                    RelaunchTicket.Consume(ticketFile, DateTime.UtcNow, out var ticketPid) &&
                    ticketPid == 4242);
                Check("重定向票券 一张票只能用一次",
                    !RelaunchTicket.Consume(ticketFile, DateTime.UtcNow, out _));

                RelaunchTicket.Issue(ticketFile, 777);
                Check("重定向票券 超过有效期即失效",
                    !RelaunchTicket.Consume(ticketFile, DateTime.UtcNow.AddSeconds(31), out _));
                Check("重定向票券 失效票券已被清理", !File.Exists(ticketFile));

                RelaunchTicket.Issue(ticketFile, 888);
                RelaunchTicket.Revoke(ticketFile);
                Check("重定向票券 撤销后不再生效",
                    !RelaunchTicket.Consume(ticketFile, DateTime.UtcNow, out _));
            }
            finally
            {
                try { Directory.Delete(ticketDir, recursive: true); } catch { }
            }

            // ---- v8：托盘菜单不可在打开后立刻被“前台切走”误判关闭 ----
            // 背景：WPF 弹出菜单是 WS_EX_NOACTIVATE 的，打开时前台仍是任务栏（explorer）。
            // 1.4.0 用“前台不是本进程就关”导致菜单 120ms 内被收掉（闪一下就没）。
            // 这里用假句柄 + 假进程号把四类情况钉住，杜绝该回归再次出现。
            var selfPid = 100;
            var taskbar = new IntPtr(1);   // 打开菜单时的前台（explorer/任务栏）
            var desktop = new IntPtr(2);   // 同一进程的桌面窗口（explorer/Progman）
            var ownMenu = new IntPtr(3);   // 本进程窗口
            var stranger = new IntPtr(4);  // 另一个程序的窗口
            var unknown = new IntPtr(5);   // 取不到进程信息
            int PidOf(IntPtr h)
            {
                if (h == taskbar || h == desktop) return 200;   // explorer
                if (h == ownMenu) return selfPid;
                if (h == stranger) return 300;                  // 其它应用
                return 0;
            }
            Check("托盘菜单 前台仍是打开时的任务栏不关闭",
                !TrayForegroundPolicy.HasSwitchedAway(taskbar, taskbar, selfPid, PidOf));
            Check("托盘菜单 任务栏切到桌面不关闭",
                !TrayForegroundPolicy.HasSwitchedAway(desktop, taskbar, selfPid, PidOf));
            Check("托盘菜单 前台切到本进程窗口不关闭",
                !TrayForegroundPolicy.HasSwitchedAway(ownMenu, taskbar, selfPid, PidOf));
            Check("托盘菜单 前台取不到进程时不关闭",
                !TrayForegroundPolicy.HasSwitchedAway(unknown, taskbar, selfPid, PidOf));
            Check("托盘菜单 前台为 0 时不关闭",
                !TrayForegroundPolicy.HasSwitchedAway(IntPtr.Zero, taskbar, selfPid, PidOf));
            Check("托盘菜单 前台切到其它程序才关闭",
                TrayForegroundPolicy.HasSwitchedAway(stranger, taskbar, selfPid, PidOf));

            // ---- 路径安全 ----
            Check("拒绝 http URL", ShortcutResolver.CleanPath("https://example.com/a.lnk", false) is null);
            Check("拒绝 UNC", ShortcutResolver.CleanPath(@"\\server\share\a.lnk", false) is null);
            Check("拒绝 shell 虚拟项", ShortcutResolver.CleanPath("shell:AppsFolder", false) is null);

            // ---- 功能 4：桌面判定（只比较目录字符串，不创建/修改任何桌面文件）----
            var userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            Check("功能4 桌面根目录条目被识别", DesktopIconService.IsOnDesktop(Path.Combine(userDesktop, "任意.lnk")));
            Check("功能4 非桌面目录不被当作桌面项", !DesktopIconService.IsOnDesktop(
                Path.Combine(AppPaths.Root, "not-on-desktop.lnk")));

            // ---- 功能 4：重复项必须显式告知原因（不得静默跳过）----
            var dupTemp = Path.Combine(AppPaths.Root, "selftest-dup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dupTemp);
            try
            {
                var dupFile = Path.Combine(dupTemp, "dup.txt");
                File.WriteAllText(dupFile, "dup", new UTF8Encoding(false));
                var service = new ReferenceService();
                var dupFolder = new BigFolderModel { Name = "dup" };
                service.AddPaths(dupFolder, new[] { dupFile });
                var skippedReasons = new List<string>();
                var second = service.AddPaths(dupFolder, new[] { dupFile },
                    onSkipped: (_, reason) => skippedReasons.Add(reason));
                Check("功能4 重复拖入被拒绝且给出原因",
                    second == 0 && dupFolder.Items.Count == 1 && skippedReasons.Count == 1);
            }
            finally
            {
                try { Directory.Delete(dupTemp, recursive: true); } catch { }
            }

            // ---- A3：加入引用不得改变源文件哈希 ----
            // 自测临时目录放在应用数据目录内，避免受限账户/沙箱对系统 %TEMP% 的 ACL 拒绝；
            // 测试结束在 finally 中递归删除，不污染用户配置。
            var temp = Path.Combine(AppPaths.Root, "selftest-temp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                var file = Path.Combine(temp, "a3.txt");
                File.WriteAllText(file, "A3 hash must not change", new UTF8Encoding(false));
                var before = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
                var folder = new BigFolderModel { Name = "A3" };
                var added = new ReferenceService().AddPaths(folder, new[] { file });
                var after = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
                Check("A3 只引用不修改源文件", added == 1 && before == after && File.Exists(file));

                // F3 路径管线：普通文件夹同样只登记路径，不移动/复制。
                var folderPath = Path.Combine(temp, "folder-ref");
                Directory.CreateDirectory(folderPath);
                var folderModel = new BigFolderModel { Name = "F3-folder" };
                var addedFolder = new ReferenceService().AddPaths(folderModel, new[] { folderPath });
                Check("F3 支持拖入文件夹引用", addedFolder == 1 && Directory.Exists(folderPath) &&
                                                  folderModel.Items[0].SourcePath == folderPath);
            }
            finally
            {
                try { Directory.Delete(temp, recursive: true); } catch { }
            }

            // ---- v4 保管库：移入 / 同名不覆盖 / 还原 / 退出后重新收纳 ----
            // 自测不碰真实桌面：constructor 传 requireDesktop=false，在应用数据目录内验证移动流程。
            var vaultRoot = Path.Combine(AppPaths.Root, "selftest-vault-" + Guid.NewGuid().ToString("N"));
            var deskDir = Path.Combine(AppPaths.Root, "selftest-desk-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(deskDir);
            try
            {
                var vault = new VaultService(vaultRoot, requireDesktop: false);
                var vaultFolder = new BigFolderModel { Name = "vault" };

                var fileA = Path.Combine(deskDir, "a.txt");
                File.WriteAllText(fileA, "vault-a", new UTF8Encoding(false));
                var itemA = new IconReference { SourcePath = fileA, DisplayName = "a.txt" };
                vaultFolder.Items.Add(itemA);

                bool storedA = vault.TryStore(vaultFolder, itemA, out var storeError);
                Check("保管库 移入后原位置不再存在", storedA && !File.Exists(fileA), storeError);
                Check("保管库 文件确实进入保管库", File.Exists(itemA.SourcePath) && itemA.InVault &&
                                                      itemA.Storage == ItemStorage.Vault);
                Check("保管库 记录原始桌面路径",
                    string.Equals(itemA.OriginalPath, fileA, StringComparison.OrdinalIgnoreCase));

                // 同名冲突：第二个同名文件必须换名存放，绝不覆盖。
                File.WriteAllText(fileA, "vault-b", new UTF8Encoding(false));
                var itemB = new IconReference { SourcePath = fileA, DisplayName = "a.txt" };
                vaultFolder.Items.Add(itemB);
                vault.TryStore(vaultFolder, itemB, out _);
                Check("保管库 同名文件不覆盖",
                    itemB.SourcePath != itemA.SourcePath && File.Exists(itemA.SourcePath) && File.Exists(itemB.SourcePath));

                // 取出：文件回原位，条目转为纯引用。
                Check("保管库 还原回原路径",
                    vault.TryRestore(itemA, keepStorage: false, out var restoreError) &&
                    File.Exists(fileA) && itemA.Storage == ItemStorage.Reference, restoreError);

                // 退出：keepStorage=true 只挪文件、保留“应收纳”标记；启动核对后再收回保管库。
                Check("保管库 退出还原保留标记",
                    vault.TryRestore(itemB, keepStorage: true, out _) &&
                    File.Exists(itemB.SourcePath) && itemB.Storage == ItemStorage.Vault && !itemB.InVault);
                vault.Reconcile(new List<BigFolderModel> { vaultFolder });
                Check("保管库 启动核对重新收纳", itemB.InVault && itemB.Storage == ItemStorage.Vault &&
                                                   File.Exists(itemB.SourcePath));
                Check("保管库 同卷判定正确", VaultService.IsSameVolume(deskDir, vaultRoot));
            }
            finally
            {
                try { Directory.Delete(deskDir, recursive: true); } catch { }
                try { Directory.Delete(vaultRoot, recursive: true); } catch { }
            }

            // ---- 全部 R×C 组合抽样：覆盖 1×2..6×6，M=N−1、N、N+1、N+3、N+4 ----
            bool allCombinations = true;
            for (int r = 1; r <= 6; r++)
            {
                for (int c = 1; c <= 6; c++)
                {
                    int n = r * c;
                    if (n < 2) continue;
                    foreach (int m in new[] { Math.Max(0, n - 1), n, n + 1, n + 3, n + 5 })
                    {
                        var layout = GridLayoutCalculator.Calculate(r, c, m);
                        int expectedLarge = m <= n ? m : n - 1;
                        int expectedThumb = m > n ? Math.Min(GridLayoutCalculator.ThumbnailCapacity, m - (n - 1)) : 0;
                        if (layout.TotalCells != n || layout.VisibleLargeCount != expectedLarge ||
                            layout.ThumbnailItemCount != expectedThumb || layout.Cells.Count != n)
                        {
                            allCombinations = false;
                            break;
                        }
                        if (m > n)
                        {
                            var last = layout.Cells[n - 1];
                            if (last.Kind != GridCellKind.ThumbnailGroup ||
                                !last.ThumbnailIndices.SequenceEqual(
                                    Enumerable.Range(n - 1, expectedThumb)))
                            {
                                allCombinations = false;
                                break;
                            }
                        }
                    }
                }
            }
            Check("全部 R×C 组合与 M 边界抽样", allCombinations);

            var config = new AppConfig();
            config.Folders.Add(new BigFolderModel { Rows = 1, Columns = 1 });
            ConfigService.Normalize(config);
            Check("配置 1x1 自动修正", config.Folders[0].Rows * config.Folders[0].Columns >= 2);

            // ---- v12.2：四种主题（浅色 / 深色 / 跟随系统 / 自动壁纸取色）----
            var themeValues = (CardTheme[])Enum.GetValues(typeof(CardTheme));
            Check("v12.2 主题共四种", themeValues.Length == 4, string.Join(",", themeValues));
            Check("v12.2 旧值 0/1 仍对应浅色/深色",
                (int)CardTheme.Light == 0 && (int)CardTheme.Dark == 1);
            Check("v12.2 主题枚举无皮肤残留",
                !Enum.GetNames(typeof(CardTheme)).Any(n => n is "White" or "Black"));
            Check("v12.2 亮度：纯白=1 / 纯黑=0",
                Math.Abs(ThemeService.Luminance(System.Windows.Media.Colors.White) - 1) < 0.001 &&
                Math.Abs(ThemeService.Luminance(System.Windows.Media.Colors.Black)) < 0.001);
            var mixHalf = ThemeService.Blend(
                System.Windows.Media.Colors.Black, System.Windows.Media.Colors.White, 0.5);
            Check("v12.2 混色 50% 黑白 ≈ 中灰", Math.Abs(mixHalf.R - 128) <= 1, $"{mixHalf.R}");
            Check("v12.2 混色比例被钳制（2.0 等价 1.0）",
                ThemeService.Blend(System.Windows.Media.Colors.Black, System.Windows.Media.Colors.White, 2.0)
                    == System.Windows.Media.Colors.White);

            // 主题越界值回落到浅色；四种取值全部通过校验。
            // 旧配置文件里主题是 "White"/"Black"：必须读成浅/深，不能整份配置作废。
            const string legacyThemeJson = """
                { "SchemaVersion": 6, "CardTheme": "Black", "Skin": "Immersive",
                  "Folders": [ { "Name": "旧文件夹", "Rows": 3, "Columns": 3 } ] }
                """;
            var legacyTheme = JsonSerializer.Deserialize<AppConfig>(legacyThemeJson, ConfigService.TestOptions)!;
            ConfigService.Normalize(legacyTheme);
            Check("v12.2 旧配置 \"Black\" 读成深色", legacyTheme.CardTheme == CardTheme.Dark,
                legacyTheme.CardTheme.ToString());
            Check("v12.2 旧配置的条目没有丢", legacyTheme.Folders.Count == 1 &&
                legacyTheme.Folders[0].Name == "旧文件夹");
            var whiteTheme = JsonSerializer.Deserialize<AppConfig>(
                """{ "SchemaVersion": 6, "CardTheme": "White" }""", ConfigService.TestOptions)!;
            Check("v12.2 旧配置 \"White\" 读成浅色", whiteTheme.CardTheme == CardTheme.Light);
            var serialized = JsonSerializer.Serialize(new AppConfig { CardTheme = CardTheme.Dark },
                ConfigService.TestOptions);
            Check("v12.2 新配置写的是 Dark", serialized.Contains("\"Dark\"") && !serialized.Contains("\"Black\""));

            var themeOutOfRange = new AppConfig { SchemaVersion = 7, CardTheme = (CardTheme)99 };
            ConfigService.Normalize(themeOutOfRange);
            Check("v12.2 主题越界回落浅色", themeOutOfRange.CardTheme == CardTheme.Light);
            var themeKept = new AppConfig { SchemaVersion = 7, CardTheme = CardTheme.Wallpaper };
            ConfigService.Normalize(themeKept);
            Check("v12.2 自动壁纸取色不被迁移篡改", themeKept.CardTheme == CardTheme.Wallpaper);


            // ---- v12.2：遮罩形状画到 Path 上真的能出像素（菜单里的 5 个预览就靠它）----
            try
            {
                foreach (var shape in IconMaskGeometry.Shapes)
                {
                    var preview = new System.Windows.Shapes.Path
                    {
                        Data = IconMaskGeometry.Build(shape, 24),
                        Width = 24,
                        Height = 24,
                        Stretch = System.Windows.Media.Stretch.Fill,
                        Fill = System.Windows.Media.Brushes.Red
                    };
                    preview.Measure(new System.Windows.Size(24, 24));
                    preview.Arrange(new System.Windows.Rect(0, 0, 24, 24));
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                        24, 24, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    rtb.Render(preview);
                    var buffer = new byte[24 * 24 * 4];
                    rtb.CopyPixels(buffer, 24 * 4, 0);
                    int midIndex = (12 * 24 + 12) * 4;
                    bool centerFilled = buffer[midIndex + 2] > 150;   // R 通道
                    // 取真正的角点 (0,0)：所有形状（含圆角方形）在这一点上都在形状之外。
                    int cornerIndex = (0 * 24 + 0) * 4;
                    bool cornerEmpty = buffer[cornerIndex + 3] < 40;  // A 通道
                    Check($"v12.2 {IconMaskGeometry.DisplayName(shape)} 预览可渲染",
                        centerFilled && cornerEmpty,
                        $"center={buffer[midIndex + 2]} cornerA={buffer[cornerIndex + 3]}");
                }
            }
            catch (Exception ex)
            {
                Check("v12.2 遮罩预览渲染自测可运行", false, ex.GetType().Name);
            }

            // ---- v12.2：自绘滑块（参考图样式）真的画出了“已选段” ----
            // 这条断言直接渲染控件再数像素：只看代码容易漏掉“模板/资源在弹出层里失效”的问题。
            try
            {
                var probeSlider = new DesktopBigFolder.Controls.MiniSlider(0, 60, 25.2)
                {
                    Width = 220,
                    FillBrush = System.Windows.Media.Brushes.Red,
                    TrackBrush = System.Windows.Media.Brushes.LightGray
                };
                probeSlider.Measure(new System.Windows.Size(220, 28));
                probeSlider.Arrange(new System.Windows.Rect(0, 0, 220, 28));
                probeSlider.UpdateLayout();

                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    220, 28, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(probeSlider);
                int stride = 220 * 4;
                var pixels = new byte[stride * 28];
                rtb.CopyPixels(pixels, stride, 0);

                byte[] RowColor(int row, int column)
                {
                    int index = row * stride + column * 4;
                    return new[] { pixels[index + 2], pixels[index + 1], pixels[index] }; // BGR → RGB
                }

                var left = RowColor(14, 30);    // 已选段内部
                var right = RowColor(14, 200);  // 未选段（时间轴右侧）
                Check("v12.2 滑块已选段为填充色（红）",
                    left[0] > 180 && left[1] < 90 && left[2] < 90,
                    $"rgb=({left[0]},{left[1]},{left[2]})");
                Check("v12.2 滑块未选段保持灰色轨道",
                    Math.Abs(right[0] - right[1]) < 12 && Math.Abs(right[1] - right[2]) < 12,
                    $"rgb=({right[0]},{right[1]},{right[2]})");
                int distance = Math.Abs(left[0] - right[0]) + Math.Abs(left[1] - right[1]) +
                               Math.Abs(left[2] - right[2]);
                Check("v12.2 滑块两侧颜色确实不同（说明填充有宽度）", distance > 120, $"distance={distance}");
            }
            catch (Exception ex)
            {
                Check("v12.2 滑块渲染自测可运行", false, ex.GetType().Name);
            }

            // ---- v12.2：图标遮罩（5 种形状 + 无）----
            Check("v12.2 遮罩形状共 5 种", IconMaskGeometry.Shapes.Length == 5);
            Check("v12.2 形状顺序与参考图一致",
                IconMaskGeometry.Shapes.SequenceEqual(new[]
                {
                    IconMask.Rounded, IconMask.Square, IconMask.Leaf, IconMask.Squircle, IconMask.Circle
                }));
            Check("v12.2 “无”不产生几何", IconMaskGeometry.Build(IconMask.None, 48) is null);
            foreach (var shape in IconMaskGeometry.Shapes)
            {
                var geometry = IconMaskGeometry.Build(shape, 48);
                Check($"v12.2 {IconMaskGeometry.DisplayName(shape)} 几何铺满 48×48",
                    geometry is not null &&
                    Math.Abs(geometry.Bounds.Width - 48) < 0.6 &&
                    Math.Abs(geometry.Bounds.Height - 48) < 0.6,
                    geometry?.Bounds.ToString() ?? "null");
                Check($"v12.2 {IconMaskGeometry.DisplayName(shape)} 几何已冻结（可跨窗口复用）",
                    geometry?.IsFrozen == true);
            }
            // 圆形的四角必须留空（真实裁剪），圆角方形的四角必须被填满。
            var circle = IconMaskGeometry.Build(IconMask.Circle, 48)!;
            var rounded = IconMaskGeometry.Build(IconMask.Rounded, 48)!;
            Check("v12.2 圆形四角为空", !circle.FillContains(new System.Windows.Point(1, 1)));
            Check("v12.2 圆角方形四角附近被填满", rounded.FillContains(new System.Windows.Point(4, 4)));
            Check("v12.2 叶形右下角接近直角",
                IconMaskGeometry.Build(IconMask.Leaf, 48)!.FillContains(new System.Windows.Point(46.5, 46.5)));
            Check("v12.2 遮罩几何按尺寸缓存（同实例）",
                ReferenceEquals(IconMaskGeometry.Build(IconMask.Rounded, 48),
                    IconMaskGeometry.Build(IconMask.Rounded, 48.1)));
            Check("v12.2 遮罩名称都有中文说明",
                IconMaskGeometry.Shapes.All(x => !string.IsNullOrWhiteSpace(IconMaskGeometry.DisplayName(x))));

            var maskConfig = new AppConfig { SchemaVersion = 7, IconMask = (IconMask)42 };
            ConfigService.Normalize(maskConfig);
            Check("v12.2 遮罩越界回落“无”", maskConfig.IconMask == IconMask.None);
            Check("v19 配置结构版本为 13", new AppConfig().SchemaVersion == 13);

            // v1.15.3：schema 10 新增 StorageMode；旧配置（schema 9）读入后应默认 Vault，
            // 枚举越界值也要回落，避免未来手改配置把程序带进未定义状态。
            Check("v15.3 默认存储模型为 Vault", new AppConfig().StorageMode == StorageModel.Vault);
            var legacyStorage = new AppConfig { SchemaVersion = 9 };
            ConfigService.Normalize(legacyStorage);
            Check("v15.3 旧配置读入后 StorageMode=Vault 且 schema 升到最新",
                legacyStorage.StorageMode == StorageModel.Vault &&
                legacyStorage.SchemaVersion == new AppConfig().SchemaVersion,
                $"mode={legacyStorage.StorageMode} schema={legacyStorage.SchemaVersion}");
            var badStorage = new AppConfig { StorageMode = (StorageModel)9 };
            ConfigService.Normalize(badStorage);
            Check("v15.3 StorageMode 越界回落 Vault", badStorage.StorageMode == StorageModel.Vault);
            var inPlaceCfg = new AppConfig { StorageMode = StorageModel.InPlace, SchemaVersion = 10 };
            ConfigService.Normalize(inPlaceCfg);
            Check("v15.3 InPlace 模型不被 Normalize 改写", inPlaceCfg.StorageMode == StorageModel.InPlace);

            // ---- v1.16.1：缩略区瓦片必须和普通图标瓦片是「同一块格子」----
            // v1.16.0 的高亮块只有 IconSize（图标字形大小，约 56），而普通图标瓦片是
            // CellSize − Gap（约 94）——鼠标落在格里但不在正中那块小的上就没反馈，
            // 看起来就是「悬浮缩略区不亮」。这里把几何与交互都钉住。
            var thumbMetrics = CardMetrics.Calculate(3, 3, new Rect(0, 0, 1920, 1080), false);
            double expectedTile = thumbMetrics.CellSize - thumbMetrics.Gap;
            var thumbTile = new ThumbnailGroupTile(
                Array.Empty<BitmapSource?>(), thumbMetrics, IconMask.None, Brushes.Red, "测试");
            Check("v16.1 缩略区瓦片尺寸 = 一个图标格（不是图标字形大小）",
                Math.Abs(thumbTile.Width - expectedTile) < 0.01 &&
                Math.Abs(thumbTile.Height - expectedTile) < 0.01,
                $"{thumbTile.Width:0.##} / 期望 {expectedTile:0.##}（IconSize={thumbMetrics.IconSize:0.##}）");
            Check("v16.1 缩略区瓦片比 4 个小图标的内容块更大（格子才算命中区）",
                expectedTile > thumbMetrics.IconSize + 1,
                $"{expectedTile:0.##} vs {thumbMetrics.IconSize:0.##}");
            Check("v16.1 缩略区圆角与普通图标同源",
                Math.Abs(thumbTile.CornerRadius.TopLeft -
                         GridLayoutCalculator.TileCornerRadius(thumbMetrics.CornerRadius)) < 0.01,
                $"{thumbTile.CornerRadius.TopLeft:0.##}");
            Check("v16.1 图标瓦片圆角规则 = max(8, 0.55×卡片圆角)",
                Math.Abs(GridLayoutCalculator.TileCornerRadius(24) - 13.2) < 0.01 &&
                Math.Abs(GridLayoutCalculator.TileCornerRadius(0) - 8) < 0.01 &&
                Math.Abs(GridLayoutCalculator.TileCornerRadius(60) - 33) < 0.01,
                $"{GridLayoutCalculator.TileCornerRadius(24):0.##} / {GridLayoutCalculator.TileCornerRadius(60):0.##}");

            thumbTile.SetHovered(true);
            Check("v16.1 悬浮缩略区时整块铺悬停底色",
                thumbTile.IsHovered && ReferenceEquals(thumbTile.Background, Brushes.Red));
            thumbTile.SetHovered(false);
            Check("v16.1 移出缩略区后底色复原",
                !thumbTile.IsHovered && ReferenceEquals(thumbTile.Background, Brushes.Transparent));

            int expandCount = 0;
            thumbTile.ExpandRequested += () => expandCount++;
            thumbTile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonDownEvent
            });
            thumbTile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent
            });
            Check("v16.1 在缩略区左键按下并松手即展开", expandCount == 1, $"expanded={expandCount}");
            thumbTile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent
            });
            Check("v16.1 没按下过的松手不展开", expandCount == 1, $"expanded={expandCount}");

            // ---- v1.16.2：共享提示（不再每个图标一个 ToolTip 弹窗）----
            // 基准数据：9 个独立提示各开一次会留下约 14.6 MB 且不回落；
            // 换成单一共享窗口后 18 次开关只有 1.3 MB。这里钉住「瓦片不挂 ToolTip」与落点规则。
            Check("v16.2 瓦片不再挂 ToolTip（图标）",
                new IconTile(new IconReference { SourcePath = "C:\\x.lnk", DisplayName = "x" }, 88, 56, 24)
                    .ToolTip is null);
            Check("v16.2 瓦片不再挂 ToolTip（缩略区）", thumbTile.ToolTip is null);
            Check("v16.2 共享提示仍是 500ms 延迟", HoverTip.ShowDelayMs == 500);

            var tipBounds = new Rect(0, 0, 1920, 1080);
            var tipAnchor = new Rect(500, 500, 88, 88);
            var tipSize = new Size(120, 30);
            var below = HoverTip.PlaceTip(tipAnchor, tipSize, tipBounds);
            Check("v16.2 提示默认在图标正下方居中",
                Math.Abs(below.X - 484) < 0.01 && Math.Abs(below.Y - 596) < 0.01,
                below.ToString());
            var above = HoverTip.PlaceTip(new Rect(500, 1030, 88, 88), tipSize, tipBounds);
            Check("v16.2 下方放不下时翻到图标上方",
                Math.Abs(above.Y - 992) < 0.01, above.ToString());
            var clamped = HoverTip.PlaceTip(new Rect(1900, 300, 88, 56), tipSize, tipBounds);
            Check("v16.2 贴右边缘时夹回屏幕内",
                Math.Abs(clamped.X - 1800) < 0.01, clamped.ToString());
            var clampedLeft = HoverTip.PlaceTip(new Rect(-40, 300, 88, 56), tipSize, tipBounds);
            Check("v16.2 贴左边缘时夹回屏幕内", Math.Abs(clampedLeft.X) < 0.01, clampedLeft.ToString());

            // ---- v17：滑块只出整数 ----
            var intSlider = new MiniSlider(0, 30, 0) { Step = 1 };
            intSlider.Value = 12.7;
            Check("v17 滑块按整数步进取值", Math.Abs(intSlider.Value - 13) < 1e-6, $"{intSlider.Value}");
            intSlider.Value = -4;
            Check("v17 滑块下限夹到 0", Math.Abs(intSlider.Value) < 1e-6);
            intSlider.Value = 99;
            Check("v17 滑块上限夹到 30", Math.Abs(intSlider.Value - 30) < 1e-6);
            var freeSlider = new MiniSlider(0, 1, 0);
            freeSlider.Value = 0.37;
            Check("v17 未设步长时保持连续（透明度内部 0–1）", Math.Abs(freeSlider.Value - 0.37) < 1e-6,
                $"{freeSlider.Value}");

            // ---- v12.3：界面用语统一（只叫“大文件夹”）----
            var uiTexts = new[]
            {
                UiText.Product, UiText.NewFolder, UiText.ShowFolderName, UiText.ShowItemNames,
                UiText.LockAll, UiText.FolderShadow, UiText.HideAll,
                UiText.CornerRadius, UiText.PanelBlurRadius, UiText.IconShape,
                UiText.ThemeMenu, UiText.DisableAnimations, UiText.NameSizeMenu,
                UiText.NameFontMenu, UiText.NameBackgroundOpacity, UiText.DeleteTitle,
                UiText.RemoveItem, UiText.DeleteConfirm("演示")
            };
            Check("v12.3 界面用语全部通过统一检查",
                uiTexts.All(UiText.IsUnifiedWording),
                string.Join(" | ", uiTexts.Where(t => !UiText.IsUnifiedWording(t))));
            Check("v12.3 用语检查能识别“卡片”", !UiText.IsUnifiedWording("卡片背景"));
            Check("v12.3 用语检查能识别裸“文件夹”", !UiText.IsUnifiedWording("显示文件夹名字"));
            Check("v12.3 “大文件夹”是合法写法", UiText.IsUnifiedWording("显示大文件夹名字"));
            Check("v12.3 删除确认不再出现“收纳视图”", !UiText.DeleteConfirm("X").Contains("收纳视图"));

            // ---- v12.3：遮罩填充率与“主色补底”判定 ----
            Check("v12.3 圆形填充率 ≈ π/4",
                Math.Abs(IconMaskGeometry.FillRatio(IconMask.Circle) - Math.PI / 4) < 0.01,
                $"{IconMaskGeometry.FillRatio(IconMask.Circle):0.000}");
            Check("v12.3 无遮罩填充率 = 1",
                Math.Abs(IconMaskGeometry.FillRatio(IconMask.None) - 1) < 1e-6);
            Check("v12.3 圆角方形填充率 > 0.93", IconMaskGeometry.FillRatio(IconMask.Rounded) > 0.93);
            // v13.3：判定改成“遮罩内部还剩多少透明”，半透明的方块依然要补底。
            var translucentSquare = CreateTestIcon(32, (_, _) =>
                System.Windows.Media.Color.FromArgb(40, 200, 60, 60));
            Check("v13.3 半透明图标判为需要补底",
                IconToneService.Analyze(translucentSquare, IconMask.Rounded).NeedsBackdrop,
                $"holes={1 - IconToneService.Analyze(translucentSquare, IconMask.Rounded).Coverage:0.000}");

            // 满幅红色方块：铺满遮罩，不该补底，主色必须是红。
            var fullSquare = CreateTestIcon(32, (_, _) =>
                System.Windows.Media.Color.FromArgb(255, 220, 40, 40));
            var toneFull = IconToneService.Analyze(fullSquare, IconMask.Rounded);
            Check("v12.3 铺满的图标不补主色底",
                !toneFull.NeedsBackdrop && toneFull.Coverage > 0.9, $"coverage={toneFull.Coverage:0.00}");
            Check("v12.3 主色取自图标本身（红）",
                toneFull.Dominant.R > toneFull.Dominant.G + 40,
                $"#{toneFull.Dominant.R:X2}{toneFull.Dominant.G:X2}{toneFull.Dominant.B:X2}");

            // 圆形蓝色图标放在方形遮罩里：中间留白 → 必须补底，而且主色仍是蓝。
            var circleBlue = CreateTestIcon(32, (x, y) =>
            {
                // 半径 15.5：几乎顶到 32px 方框的边缘，用来区分“真的铺满”与“差一点”。
                double dx = x - 15.5, dy = y - 15.5;
                return dx * dx + dy * dy <= 15.5 * 15.5
                    ? System.Windows.Media.Color.FromArgb(255, 30, 90, 220)
                    : System.Windows.Media.Colors.Transparent;
            });
            var toneCircle = IconToneService.Analyze(circleBlue, IconMask.Rounded);
            Check("v12.3 圆形图标在方形遮罩里需要补底", toneCircle.NeedsBackdrop,
                $"coverage={toneCircle.Coverage:0.00}");
            Check("v12.3 圆形图标主色仍是蓝", toneCircle.Dominant.B > toneCircle.Dominant.R + 40);
            var toneCircleMask = IconToneService.Analyze(circleBlue, IconMask.Circle);
            Check("v12.3 同一图标换成圆形遮罩后不再补底",
                !toneCircleMask.NeedsBackdrop,
                $"holes={(1 - toneCircleMask.Coverage):0.000}, 阈值={IconToneService.BackdropThreshold}");

            // v1.13.3：顶到画布边缘的圆形（半径 = 半边长）在超椭圆遮罩下也必须补底，
            // 否则“启用了超椭圆却还是圆形图标”。抗锯齿边缘不能再被算成实心。
            var circleTouching = CreateTestIcon(32, (x, y) =>
            {
                double dx = x - 15.5, dy = y - 15.5;
                return dx * dx + dy * dy <= 16 * 16
                    ? System.Windows.Media.Color.FromArgb(255, 30, 90, 220)
                    : System.Windows.Media.Colors.Transparent;
            });
            var toneTouching = IconToneService.Analyze(circleTouching, IconMask.Squircle);
            Check("v13.3 顶边圆形在超椭圆遮罩下要补底", toneTouching.NeedsBackdrop,
                $"coverage={toneTouching.Coverage:0.000}, 阈值={IconToneService.BackdropThreshold}");
            // 反过来：真正铺满超椭圆的图标不能被误判成需要补底。
            var squircleFull = CreateTestIcon(32, (x, y) =>
            {
                double nx = Math.Abs((x - 15.5) / 16.0), ny = Math.Abs((y - 15.5) / 16.0);
                return Math.Pow(nx, 4) + Math.Pow(ny, 4) <= 1
                    ? System.Windows.Media.Color.FromArgb(255, 60, 160, 90)
                    : System.Windows.Media.Colors.Transparent;
            });
            Check("v13.3 铺满超椭圆的图标不补底",
                !IconToneService.Analyze(squircleFull, IconMask.Squircle).NeedsBackdrop,
                $"coverage={IconToneService.Analyze(squircleFull, IconMask.Squircle).Coverage:0.000}");

            var transparentIcon = CreateTestIcon(8, (_, _) => System.Windows.Media.Colors.Transparent);
            Check("v12.3 全透明图标退回兜底色",
                IconToneService.Analyze(transparentIcon, IconMask.Rounded).Dominant == IconToneService.FallbackColor);
            var normalizedWhite = IconToneService.Normalize(System.Windows.Media.Colors.White);
            IconToneService.RgbToHsv(normalizedWhite, out _, out _, out double normalizedValue);
            Check("v12.3 过亮主色被压到亮度上限 0.72",
                Math.Abs(normalizedValue - 0.72) < 0.02, $"{normalizedValue:0.000}");

            // ---- v12：高斯模糊（半径可调，0 = 恒等）----
            // 均匀色块：模糊后每个像素都必须还是同一个值（边界钳制不能引入暗边）。
            var flat = new byte[16 * 16 * 4];
            for (int i = 0; i < flat.Length; i += 4)
            {
                flat[i] = 40; flat[i + 1] = 120; flat[i + 2] = 200; flat[i + 3] = 255;
            }
            GaussianBlur.Apply(flat, 16, 16, 12);
            bool flatKept = true;
            for (int i = 0; i < flat.Length; i += 4)
                if (flat[i] != 40 || flat[i + 1] != 120 || flat[i + 2] != 200 || flat[i + 3] != 255) flatKept = false;
            Check("v12 均匀色块模糊后仍均匀（无边缘暗边）", flatKept);

            // 半径 0：必须完全不动（滑块拖到 0 时用户要的是清晰壁纸）。
            var identity = new byte[] { 10, 20, 30, 255, 200, 100, 50, 255 };
            var identityCopy = (byte[])identity.Clone();
            GaussianBlur.Apply(identity, 2, 1, 0);
            Check("v12 半径 0 不改变任何像素", identity.SequenceEqual(identityCopy));

            // 单点脉冲：模糊后中心变暗、邻点变亮，且总量基本守恒（不是“变黑”）。
            var dot = new byte[9 * 9 * 4];
            for (int i = 0; i < dot.Length; i += 4) dot[i + 3] = 255;
            int center = (4 * 9 + 4) * 4;
            dot[center] = 255; dot[center + 1] = 255; dot[center + 2] = 255;
            GaussianBlur.Apply(dot, 9, 9, 4);
            int centerValue = dot[center];
            int neighbor = dot[(4 * 9 + 5) * 4];
            int total = 0;
            for (int i = 0; i < dot.Length; i += 4) total += dot[i];
            Check("v12 单点模糊后中心变暗、邻点被点亮",
                centerValue < 200 && centerValue > 0 && neighbor > 0,
                $"center={centerValue} neighbor={neighbor}");
            Check("v12 单点模糊后总亮度守恒（±15%）",
                Math.Abs(total - 255) <= 255 * 0.15, $"total={total}");

            // 盒式窗口必须单调：模糊半径越大，窗口越大。
            var small = GaussianBlur.BoxSizes(GaussianBlur.SigmaFor(4), 3);
            var large = GaussianBlur.BoxSizes(GaussianBlur.SigmaFor(24), 3);
            Check("v12 模糊半径越大窗口越大",
                large.Sum() > small.Sum(), $"{small.Sum()} → {large.Sum()}");

            // ---- v12：全局圆角缩放（0 = 直角，1 = 皮肤标准圆角）----
            var area3 = new System.Windows.Rect(0, 0, 1920, 1040);
            var fullRadius = CardMetrics.Calculate(3, 3, area3, false, NameStyle.DefaultFontSize,
                1);
            var halfRadius = CardMetrics.Calculate(3, 3, area3, false, NameStyle.DefaultFontSize,
                0.5);
            var zeroRadius = CardMetrics.Calculate(3, 3, area3, false, NameStyle.DefaultFontSize,
                0);
            Check("v12 圆角缩放 0 = 直角", Math.Abs(zeroRadius.CornerRadius) < 0.01,
                $"{zeroRadius.CornerRadius:0.00}");
            Check("v12 圆角缩放 0.5 = 标准圆角的一半",
                Math.Abs(halfRadius.CornerRadius - fullRadius.CornerRadius / 2) < 0.01,
                $"{halfRadius.CornerRadius:0.00} vs {fullRadius.CornerRadius:0.00}");
            Check("v12 圆角缩放不影响卡片尺寸",
                Math.Abs(zeroRadius.CardWidth - fullRadius.CardWidth) < 0.01 &&
                Math.Abs(zeroRadius.CardHeight - fullRadius.CardHeight) < 0.01);
            var clampedScale = CardMetrics.Calculate(3, 3, area3, false, NameStyle.DefaultFontSize,
                double.NaN);
            Check("v12 非法圆角缩放退回标准圆角",
                Math.Abs(clampedScale.CornerRadius - fullRadius.CornerRadius) < 0.01);
            // ---- v12.1：背景“整屏一张图、一次模糊”（桌面与任务栏不再分别模糊）----
            // 合成分辨率：按整屏物理宽的一半取，并夹在 480–1280 之间。
            var work1080 = BackdropService.WorkSize(new System.Windows.Rect(0, 0, 1920, 1080), 1.0);
            var work4k = BackdropService.WorkSize(new System.Windows.Rect(0, 0, 2560, 1440), 1.5); // 3840×2160@150%
            var workSmall = BackdropService.WorkSize(new System.Windows.Rect(0, 0, 800, 600), 1.0);
            Check("v12.1 合成分辨率 = 物理宽一半（1920@100% → 960×540）",
                work1080.Width == 960 && work1080.Height == 540, $"{work1080.Width}×{work1080.Height}");
            Check("v12.1 合成分辨率上限 1280（4K@150%）", work4k.Width == 1280,
                $"{work4k.Width}×{work4k.Height}");
            Check("v12.1 合成分辨率下限 480（小屏不糊成色块）", workSmall.Width == 480,
                $"{workSmall.Width}×{workSmall.Height}");
            Check("v12.1 合成画面与屏幕同比例",
                Math.Abs((double)work1080.Width / work1080.Height - 1920.0 / 1080) < 0.01);

            // ---- v13：模糊 0 = 关闭模糊，背景按物理分辨率合成（否则“没模糊却发虚”）----
            Check("v13 半径 0/0.2 视为关闭模糊",
                !BackdropService.NeedsBlur(0) && !BackdropService.NeedsBlur(0.2) && BackdropService.NeedsBlur(0.3));
            Check("v13 半径 16 仍走模糊路径", BackdropService.NeedsBlur(16));
            var workSharp = BackdropService.WorkSize(new System.Windows.Rect(0, 0, 1920, 1080), 1.5, sharp: true);
            Check("v13 关闭模糊时按物理分辨率合成", workSharp.Width == 2880, $"{workSharp.Width}×{workSharp.Height}");
            var workSharp4k = BackdropService.WorkSize(new System.Windows.Rect(0, 0, 2560, 1440), 2.0, sharp: true);
            Check("v13 清晰合成的分辨率上限 4096", workSharp4k.Width == 4096, $"{workSharp4k.Width}");
            Check("v13 模糊路径仍是半分辨率（省内存）",
                BackdropService.WorkSize(new System.Windows.Rect(0, 0, 1920, 1080), 1.5).Width == 1280);

            // ---- v17：任务栏拼接已彻底移除（背景只由壁纸生成）----
            Check("v17 背景服务不再有任务栏截图/映射入口",
                typeof(BackdropService).GetMethod("TaskbarRectDip", System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static) is null &&
                typeof(BackdropService).GetMethod("EnsureTaskbarShot", System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Static) is null);
            Check("v17 配置里不再有 BlurTaskbar 字段",
                typeof(AppConfig).GetProperty("BlurTaskbar") is null);
            var schemaEleven = new AppConfig { SchemaVersion = 10 };
            ConfigService.Normalize(schemaEleven);
            // v1.18.0：schema 升到 12；旧配置没有 CardStyle 字段，必须落到“静态模糊”，
            // 否则升级后所有卡片会从“玻璃 + 壁纸模糊”突变成纯色。
            Check("v19 旧配置升级到 schema 13，动效默认开且形式回落静态模糊",
                schemaEleven.SchemaVersion == 13 && !schemaEleven.DisableAnimations &&
                schemaEleven.CardStyle == CardStyle.StaticBlur);
            Check("v17 动效开关可关闭并可恢复",
                MotionProfile.SetEnabled(false) && !MotionProfile.Enabled &&
                MotionProfile.SetEnabled(true) && MotionProfile.Enabled);

            Check("v12 模糊半径钳制在 0–30",
                Math.Abs(AppearanceLimits.ClampBlurRadius(-5)) < 0.001 &&
                Math.Abs(AppearanceLimits.ClampBlurRadius(99) - AppearanceLimits.MaxPanelBlurRadius) < 0.001 &&
                Math.Abs(AppearanceLimits.ClampBlurRadius(double.NaN) - AppearanceLimits.DefaultPanelBlurRadius) < 0.001);

            // ---- v12：分辨率 / 缩放一致性（DIP 布局在所有屏幕上都不越界）----
            // 每组是“该屏幕在 96 DPI 下的工作区 DIP”，等价于同一物理屏在 100%/125%/150%/200% 下的逻辑尺寸。
            var screens = new (string Name, double Width, double Height)[]
            {
                ("1366×768@100%", 1366, 728),
                ("1920×1080@100%", 1920, 1040),
                ("1920×1080@125%", 1536, 832),
                ("1920×1080@150%", 1280, 693),
                ("2560×1440@150%", 1707, 920),
                ("3440×1440@100%", 3440, 1392),
                ("3840×2160@200%", 1920, 1040),
            };
            bool allInside = true, allCellOk = true, allIconOk = true, allPageOk = true;
            var detail = new StringBuilder();
            foreach (var screen in screens)
            {
                // 展开视图内容区 = 工作区去掉标题行与页码行，再左右各留 96。
                double titleRow = Math.Clamp(screen.Height * 0.13, 110, 220);
                double footerRow = Math.Clamp(screen.Height * 0.08, 70, 120);
                double canvasWidth = Math.Max(240, screen.Width - 96 * 2);
                double canvasHeight = Math.Max(160, screen.Height - titleRow - footerRow);
                var layout = ExpandedLayoutCalculator.Calculate(
                    new System.Windows.Size(canvasWidth, canvasHeight), 12);

                if (layout.OriginX < -0.01 || layout.OriginY < -0.01 ||
                    layout.OriginX + layout.GridWidth > canvasWidth + 0.01 ||
                    layout.OriginY + layout.GridHeight > canvasHeight + 0.01)
                {
                    allInside = false;
                    detail.Append($"{screen.Name}:越界 ");
                }
                if (layout.CellWidth < ExpandedLayoutCalculator.MinCellWidth - 0.01 ||
                    layout.CellWidth > ExpandedLayoutCalculator.MaxCellWidth + 0.01)
                {
                    allCellOk = false;
                    detail.Append($"{screen.Name}:单元={layout.CellWidth:0} ");
                }
                if (layout.IconSize < ExpandedLayoutCalculator.MinIconSize - 0.01 ||
                    layout.IconSize > ExpandedLayoutCalculator.MaxIconSize + 0.01)
                {
                    allIconOk = false;
                    detail.Append($"{screen.Name}:图标={layout.IconSize:0} ");
                }
                if (layout.PageCount < 1 || layout.PerPage < 1 || layout.Rows < 1 || layout.Columns < 3)
                {
                    allPageOk = false;
                    detail.Append($"{screen.Name}:页/行列异常 ");
                }
            }
            Check("v12 所有分辨率与缩放比例下网格都不越界", allInside, detail.ToString());
            Check("v12 所有分辨率与缩放比例下单元宽度都在 180–300",
                allCellOk, detail.ToString());
            Check("v12 所有分辨率与缩放比例下图标都在 104–190",
                allIconOk, detail.ToString());
            Check("v12 所有分辨率与缩放比例下至少一页且列数 ≥3",
                allPageOk, detail.ToString());

            // 同一物理屏换缩放比例：1080p 在 100%/125%/150% 下逻辑尺寸等比缩小，
            // 列数只能变少不能变多（否则高缩放下图标会挤成一堆）。
            var at100 = ExpandedLayoutCalculator.Calculate(new System.Windows.Size(1728, 814), 12);
            var at125 = ExpandedLayoutCalculator.Calculate(new System.Windows.Size(1344, 738), 12);
            var at150 = ExpandedLayoutCalculator.Calculate(new System.Windows.Size(1088, 603), 12);
            Check("v12 缩放越大列数越少（视觉密度一致）",
                at100.Columns >= at125.Columns && at125.Columns >= at150.Columns,
                $"{at100.Columns}/{at125.Columns}/{at150.Columns}");
            Check("v12 缩放后图标物理尺寸不缩小（DIP 一致）",
                at150.IconSize >= ExpandedLayoutCalculator.MinIconSize - 0.01,
                $"{at150.IconSize:0}");
            // ---- v12.4：壁纸放置校准（分块配准）----
            {
                const int pw = 320, ph = 180;
                var pred = new byte[pw * ph * 4];
                for (int y = 0; y < ph; y++)
                {
                    for (int x = 0; x < pw; x++)
                    {
                        int i = (y * pw + x) * 4;
                        pred[i] = (byte)(x * 255 / pw);
                        pred[i + 1] = (byte)(y * 255 / ph);
                        pred[i + 2] = (byte)((x * 2 + y) % 96 + 40);
                        pred[i + 3] = 255;
                    }
                }

                // 高对比方块：给配准提供“唯一位置”的特征，避免纯渐变自相似。
                void FillBlock(byte[] buf, int w, int x0, int y0, int bw, int bh, byte b, byte g, byte r)
                {
                    for (int y = y0; y < y0 + bh && y < ph; y++)
                        for (int x = x0; x < x0 + bw && x < w; x++)
                        {
                            int i = (y * w + x) * 4;
                            buf[i] = b; buf[i + 1] = g; buf[i + 2] = r;
                        }
                }
                FillBlock(pred, pw, 40, 20, 30, 24, 240, 30, 30);
                FillBlock(pred, pw, 200, 90, 40, 30, 30, 240, 60);
                FillBlock(pred, pw, 120, 140, 36, 22, 250, 250, 40);

                // 造一张“放大 2 倍并平移 (6,14)”的“实际桌面”。
                int aw = 640, ah = 360;
                const double sc = 2.0;
                const int shiftX = 6, shiftY = 14;
                var act = new byte[aw * ah * 4];
                for (int y = 0; y < ah; y++)
                {
                    for (int x = 0; x < aw; x++)
                    {
                        int sx = (int)(x / sc) - shiftX;
                        int sy = (int)(y / sc) - shiftY;
                        int i = (y * aw + x) * 4;
                        if (sx >= 0 && sy >= 0 && sx < pw && sy < ph)
                        {
                            int j = (sy * pw + sx) * 4;
                            act[i] = pred[j]; act[i + 1] = pred[j + 1];
                            act[i + 2] = pred[j + 2]; act[i + 3] = 255;
                        }
                        else
                        {
                            act[i] = 0; act[i + 1] = 0; act[i + 2] = 0; act[i + 3] = 255;
                        }
                    }
                }

                var (dx, dy) = WallpaperAlignment.Estimate(pred, pw, ph, act, aw, ah, 24, 24);
                Check("v12.4 校准备能估出已知平移",
                    Math.Abs(dx - shiftX) <= 2 && Math.Abs(dy - shiftY) <= 2,
                    $"({dx},{dy}) 期望 ({shiftX},{shiftY})");

                var (zx, zy) = WallpaperAlignment.Estimate(pred, pw, ph, pred, pw, ph, 24, 24);
                Check("v12.4 已经对齐时不产生额外偏移", zx == 0 && zy == 0, $"({zx},{zy})");

                var exclude = new List<System.Windows.Rect> { new(0, 0, 80, 60) };
                var (ex, ey) = WallpaperAlignment.Estimate(pred, pw, ph, act, aw, ah, 24, 24, exclude);
                Check("v12.4 排除卡片区域后配准仍正确",
                    Math.Abs(ex - shiftX) <= 2 && Math.Abs(ey - shiftY) <= 2, $"({ex},{ey})");

                // 坐标换算：work 像素 → DIP 必须按显示器尺寸等比放大。
                var dip = WallpaperAlignment.ToDip(31, 0, new System.Windows.Rect(0, 0, 3440, 1440), 1280, 536);
                Check("v12.4 偏移换算到 DIP 正确", Math.Abs(dip.Y - 0) < 0.01 && Math.Abs(dip.X - 83.3) < 2,
                    $"({dip.X:0.#},{dip.Y:0.#})");
            }

            // ---- v12.4：双击桌面隐藏图标已彻底移除 ----
            Check("v12.4 交互监听不再暴露双击事件",
                typeof(DesktopInteractionWatcher).GetEvent("DesktopDoubleClicked") is null);
            Check("v12.4 桌面图标服务不再提供系统图标开关",
                typeof(DesktopIconService).GetMethod("TryHideSystemIcons") is null
                && typeof(DesktopIconService).GetMethod("RestoreSystemIcons") is null);
            // ---- v12.5：“大文件夹背景”高斯模糊已彻底移除 ----
            Check("v12.5 配置不再有卡片模糊字段",
                typeof(AppConfig).GetProperty("CardBlurEnabled") is null
                && typeof(AppConfig).GetProperty("CardBlurRadius") is null
                && typeof(AppConfig).GetProperty("LiveWallpaper") is null);
            Check("v12.5 外观常量不再保留卡片模糊半径",
                typeof(AppearanceLimits).GetProperty("MaxCardBlurRadius") is null
                && typeof(AppearanceLimits).GetMethod("ClampCardBlurRadius") is null);
            Check("v12.5 卡片不再提供磨砂表面接口",
                typeof(DesktopBigFolder.Views.BigFolderCard).GetMethod("SetCardBlur") is null
                && typeof(DesktopBigFolder.Views.BigFolderCard).GetMethod("RefreshSurfaceNow") is null);
            Check("v12.5 背景服务不再生成卡片模糊画刷",
                typeof(BackdropService).GetMethod("CreateCardBrush") is null
                && typeof(BackdropService).GetMethod("CreateLiveCardBrush") is null);
            Check("v12.5 实时取帧服务已移除",
                typeof(SelfTestRunner).Assembly.GetType("DesktopBigFolder.Services.LiveWallpaperService") is null);

            // ---- v12.5：菜单文案与开关语义 ----
            Check("v12.5 隐藏开关文案固定", UiText.HideAll == "隐藏所有大文件夹", UiText.HideAll);
            Check("v12.5 名称大小文案", UiText.NameSizeMenu == "大文件夹名称大小", UiText.NameSizeMenu);
            Check("v12.5 名称字体文案", UiText.NameFontMenu == "大文件夹名称字体", UiText.NameFontMenu);
            Check("v17 模糊数值文案", UiText.PanelBlurRadius == "大文件夹模糊数值", UiText.PanelBlurRadius);
            Check("v17 图标形状文案", UiText.IconShape == "图标形状", UiText.IconShape);
            Check("v17 关闭所有动效文案", UiText.DisableAnimations == "关闭所有动效", UiText.DisableAnimations);

            // ---- v1.18.0：表面形式（纯色 / 静态模糊 / 实时模糊）----
            Check("v18 默认形式为静态模糊", new AppConfig().CardStyle == CardStyle.StaticBlur);
            Check("v18 形式枚举恰好三值", Enum.GetValues<CardStyle>().Length == 3);
            Check("v18 透明度钳制在 0–1",
                Math.Abs(AppearanceLimits.ClampCardOpacity(-1)) < 1e-6 &&
                Math.Abs(AppearanceLimits.ClampCardOpacity(2) - 1) < 1e-6 &&
                Math.Abs(AppearanceLimits.ClampCardOpacity(double.NaN) -
                         AppearanceLimits.DefaultCardOpacity) < 1e-6);
            Check("v18 实时帧率钳制在上下限之间",
                AppearanceLimits.ClampLiveBlurFps(1) == AppearanceLimits.MinLiveBlurFps &&
                AppearanceLimits.ClampLiveBlurFps(999) == AppearanceLimits.MaxLiveBlurFps &&
                AppearanceLimits.ClampLiveBlurFps(0) == AppearanceLimits.DefaultLiveBlurFps);
            Check("v18 形式与透明度文案",
                UiText.CardStyleMenu == "大文件夹形式" && UiText.CardOpacity == "大文件夹透明度");
            Check("v18 新增文案仍符合用语统一",
                UiText.IsUnifiedWording(UiText.CardStyleMenu) &&
                UiText.IsUnifiedWording(UiText.CardOpacity));
            Check("v18 实时模糊服务可被反射找到",
                typeof(SelfTestRunner).Assembly.GetType("DesktopBigFolder.Services.LiveBlurService") is not null);
            Check("v18 卡片提供实时帧入口",
                typeof(DesktopBigFolder.Views.BigFolderCard).GetMethod("SetLiveBlurFrame") is not null &&
                typeof(DesktopBigFolder.Views.BigFolderCard).GetMethod("SetCardBackground") is not null);
            Check("v18 抓屏排除入口存在",
                typeof(DesktopBigFolder.Native.NativeMethods).GetMethod("TrySetCaptureExcluded") is not null);
            Check("v12.5 壁纸校准可由宿主注入卡片矩形",
                typeof(DesktopBigFolder.Services.BackdropService).GetProperty("CardsProvider") is not null);

            // ---- v12.6：内存整理与展开面板回收 ----
            try
            {
                // 只交还工作集（不压堆），验证 P/Invoke 与调用路径可用。
                MemoryService.Trim(collect: false);
                Check("v12.6 内存整理可执行", true);
            }
            catch (Exception ex)
            {
                Check("v12.6 内存整理可执行", false, ex.GetType().Name);
            }
            Check("v12.6 App 提供空闲整理与面板回收",
                typeof(SelfTestRunner).Assembly.GetType("DesktopBigFolder.App")?
                    .GetMethod("ScheduleMemoryTrim", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic) is not null
                && typeof(SelfTestRunner).Assembly.GetType("DesktopBigFolder.App")?
                    .GetMethod("RecyclePanel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic) is not null);
        }
        catch (Exception ex)
        {
            lines.Add("FAIL  自测异常：" + ex);
            failures++;
        }

        // ---- v14：液态玻璃配方（wisland 同款五层结构）----
        try
        {
            var glassTheme = new ThemeService();
            glassTheme.Apply();
            glassTheme.SetCardTheme(CardTheme.Light);
            var lightGlass = glassTheme.Palette;
            glassTheme.SetCardTheme(CardTheme.Dark);
            var darkGlass = glassTheme.Palette;

            Check("v14 玻璃四层画刷齐全",
                lightGlass.GlassTint is not null && lightGlass.GlassSheen is not null &&
                lightGlass.GlassRim is not null && lightGlass.GlassOutline is not null &&
                lightGlass.GlassHover is not null &&
                darkGlass.GlassTint is not null && darkGlass.GlassRim is not null);
            Check("v14 深浅主题的玻璃色调不同",
                lightGlass.GlassTint is not null && darkGlass.GlassTint is not null &&
                !ReferenceEquals(lightGlass.GlassTint, darkGlass.GlassTint));
            Check("v14 高光边为上亮下暗的纵向渐变",
                darkGlass.GlassRim is System.Windows.Media.LinearGradientBrush rim &&
                rim.GradientStops.Count >= 2 &&
                rim.GradientStops[0].Color.A > rim.GradientStops[rim.GradientStops.Count - 1].Color.A);

            // 真正离屏渲染一次：中心必须有像素，圆角外的角落必须保持透明
            //（后者能一次性抓出“裁切/溢出/圆角半径算错”这类视觉回归）。
            var glassProbe = new DesktopBigFolder.Controls.GlassSurface
            {
                Width = 120,
                Height = 120,
                Radius = 28
            };
            glassProbe.SetBrushes(darkGlass.GlassTint, darkGlass.GlassSheen,
                darkGlass.GlassRim, darkGlass.GlassOutline, darkGlass.GlassHover);
            glassProbe.Measure(new System.Windows.Size(120, 120));
            glassProbe.Arrange(new System.Windows.Rect(0, 0, 120, 120));
            var glassBitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                120, 120, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            glassBitmap.Render(glassProbe);
            var center = new byte[4];
            var corner = new byte[4];
            glassBitmap.CopyPixels(new System.Windows.Int32Rect(60, 60, 1, 1), center, 4, 0);
            glassBitmap.CopyPixels(new System.Windows.Int32Rect(1, 1, 1, 1), corner, 4, 0);
            Check("v14 玻璃中心有像素、圆角外保持透明",
                center[3] > 0 && corner[3] == 0, $"centerA={center[3]}, cornerA={corner[3]}");

            glassTheme.SetCardTheme(CardTheme.Wallpaper);
            glassTheme.Dispose();
        }
        catch (Exception ex)
        {
            Check("v14 玻璃自测可运行", false, ex.GetType().Name);
        }

        // ---- v14.1：缩略区零溢出 / 大圆角手柄 / 跟随系统 ----
        try
        {
            const double gap = CardMetrics.ThumbnailGap;
            var t22 = GridLayoutCalculator.ThumbnailLayout(56, 2, 2, gap, 4);
            var t12 = GridLayoutCalculator.ThumbnailLayout(56, 1, 2, gap, 2);
            var t11 = GridLayoutCalculator.ThumbnailLayout(56, 1, 1, gap, 1);

            Check("v14.1 缩略 2×2 外框等于内容（无溢出）",
                Math.Abs(t22.Width - (2 * t22.Icon + gap)) < 0.01 &&
                Math.Abs(t22.Height - (2 * t22.Icon + gap)) < 0.01 &&
                Math.Abs(t22.Width - 56) < 0.01,
                $"{t22.Icon:0.##}/{t22.Width:0.##}/{t22.Height:0.##}");

            Check("v14.1 缩略 1×2 外框按形状给宽高",
                Math.Abs(t12.Width - (2 * t12.Icon + gap)) < 0.01 &&
                Math.Abs(t12.Height - t12.Icon) < 0.01,
                $"{t12.Width:0.##}×{t12.Height:0.##}");

            Check("v14.1 缩略 1×1 外框等于单图标",
                Math.Abs(t11.Width - t11.Icon) < 0.01 && Math.Abs(t11.Height - t11.Icon) < 0.01,
                $"{t11.Icon:0.##}");

            // 大圆角：手柄沿 45° 内推后，手柄内角必须落在圆角圆内（否则落在透明区，点不到）。
            double inset = CardMetrics.CornerGripInset(60);
            double gripInner = inset + 16;              // 手柄朝卡片中心的那只角
            double dx = 60 - gripInner;                 // 到圆心 (60,60) 的轴向距离
            bool insideCorner = Math.Sqrt(dx * dx + dx * dx) <= 60;
            Check("v14.1 圆角 60 时角手柄落在可见圆角内", inset > 0 && insideCorner,
                $"inset={inset:0.##}, 内角距圆心={Math.Sqrt(dx * dx + dx * dx):0.#}");
            Check("v14.1 小圆角不内推（保持贴角）", CardMetrics.CornerGripInset(16) == 0);

            // 跟随系统：能解析出完整调色板（含强调色玻璃层），不抛异常。
            using var sysTheme = new ThemeService();
            sysTheme.SetCardTheme(CardTheme.System);
            var sysPalette = sysTheme.Palette;
            Check("v14.1 跟随系统生成完整调色板",
                sysPalette.Background is not null && sysPalette.GlassTint is not null &&
                sysPalette.GlassRim is not null,
                $"accent=#{sysTheme.AccentColor.R:X2}{sysTheme.AccentColor.G:X2}{sysTheme.AccentColor.B:X2}");

            // ---- v1.18.0：三种表面形式的调色板差异（不创建任何窗口，可在自测里跑）----
            // 纯色形态必须“没有玻璃画刷”（卡片据此折叠玻璃层、改用不透明底色），
            // 两种模糊形态必须“有玻璃画刷”（否则卡片会退成纯色，模糊底无处可放）。
            sysTheme.SetCardStyle(CardStyle.Solid);
            var solidPalette = sysTheme.Palette;
            Check("v18 纯色形态不生成玻璃画刷",
                solidPalette.Style == CardStyle.Solid && solidPalette.GlassTint is null &&
                solidPalette.GlassRim is null && solidPalette.Background is not null);

            // 纯色底色 alpha 必须随透明度变化：这是“透明度百分比可调”的直接证据。
            sysTheme.SetCardOpacity(0.5);
            int alphaHalf = MaxAlpha(sysTheme.Palette.Background);
            sysTheme.SetCardOpacity(1.0);
            int alphaFull = MaxAlpha(sysTheme.Palette.Background);
            Check("v18 纯色调色板底色 alpha 随透明度变化",
                alphaFull > alphaHalf && alphaHalf > 0,
                $"50%={alphaHalf}, 100%={alphaFull}");

            sysTheme.SetCardStyle(CardStyle.StaticBlur);
            Check("v18 静态模糊形态生成玻璃画刷",
                sysTheme.Palette.Style == CardStyle.StaticBlur &&
                sysTheme.Palette.GlassTint is not null &&
                sysTheme.Palette.GlassSheen is not null &&
                sysTheme.Palette.GlassRim is not null &&
                sysTheme.Palette.GlassOutline is not null);

            sysTheme.SetCardStyle(CardStyle.LiveBlur);
            Check("v18 实时模糊形态同样具备玻璃层（底面由抓帧管线提供）",
                sysTheme.Palette.Style == CardStyle.LiveBlur &&
                sysTheme.Palette.GlassTint is not null);

            // ---- v1.18.0：实时抓帧管线冒烟测试 ----
            // 真的起一次后台线程、抓一次屏幕、模糊一帧、再停掉。只读屏幕像素，不创建窗口。
            // 这一步覆盖的是纯逻辑自测碰不到的部分：GDI 表面的创建/回收、线程启停、
            // 以及“抓回来的一帧确实是有效位图”（宽高大于 0 且像素不是全黑）。
            try
            {
                int frames = 0;
                int width = 0, height = 0;
                long brightness = 0;
                using var live = new LiveBlurService();
                live.FrameReady += (_, image) =>
                {
                    frames++;
                    if (image is null) return;
                    width = image.PixelWidth;
                    height = image.PixelHeight;
                    // 整张图抽样算平均亮度（只作信息输出）：壁纸可能是纯黑，
                    // 亮度为 0 是合法结果，不能作为失败判据。
                    try
                    {
                        int stride = image.PixelWidth * 4;
                        var probe = new byte[stride * image.PixelHeight];
                        image.CopyPixels(probe, stride, 0);
                        long sum = 0;
                        int count = 0;
                        int step = Math.Max(4, probe.Length / 2000 / 4 * 4);
                        for (int i = 0; i + 2 < probe.Length; i += step)
                        {
                            sum += probe[i] + probe[i + 1] + probe[i + 2];
                            count++;
                        }
                        brightness = sum / Math.Max(1, count);
                    }
                    catch { }
                };
                live.SetTargets(new[] { new LiveBlurService.Target("selftest-probe", 120, 120, 320, 240, 16) });
                live.Start();

                // 泵 400ms 消息循环：既让 Dispatcher 把后台线程回的帧派发出来，又不卡住 UI 线程。
                var framePump = new System.Windows.Threading.DispatcherFrame();
                var timer = new System.Windows.Threading.DispatcherTimer(
                    System.Windows.Threading.DispatcherPriority.Background)
                { Interval = TimeSpan.FromMilliseconds(400) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    framePump.Continue = false;
                };
                timer.Start();
                System.Windows.Threading.Dispatcher.PushFrame(framePump);
                timer.Stop();

                bool wasRunning = live.IsRunning;
                live.Stop();
                // 断言看两件事：后台线程真的启停过；产出位图的尺寸恰好是
                // 「卡片 320×240 降采样 1/2 = 160×120」——尺寸对，说明抓取 → 降采样
                // → 模糊 → 裁掉外扩边 这四步的几何全部正确。
                Check("v18 实时抓帧能产出正确尺寸的位图",
                    wasRunning && !live.IsRunning && frames > 0 &&
                    width == 160 && height == 120,
                    $"frames={frames}, {width}×{height}, 亮度={brightness}");

                // ---- v1.18.1：贴边卡片必须也能出帧 ----
                // 回归点：旧实现在「卡片外扩区越出虚拟桌面」时直接放弃整帧，于是贴着屏幕上/左/右
                // 边缘的卡片永远拿不到帧，只能退回静态壁纸底（用户实测 10 张里有 4 张这样）。
                // 这里把目标放在 (0,0)，断言它照样出帧，且尺寸仍是「200×200 降采样 1/2 = 100×100」
                // ——尺寸对说明裁掉越界部分之后，取到的仍然是卡片本体而不是被裁偏的区域。
                int edgeFrames = 0;
                int edgeW = 0, edgeH = 0;
                using (var edge = new LiveBlurService())
                {
                    edge.FrameReady += (_, image) =>
                    {
                        if (image is null) return;
                        edgeFrames++;
                        edgeW = image.PixelWidth;
                        edgeH = image.PixelHeight;
                    };
                    edge.SetTargets(new[] { new LiveBlurService.Target("selftest-edge", 0, 0, 200, 200, 24) });
                    edge.Start();

                    var edgePump = new System.Windows.Threading.DispatcherFrame();
                    var edgeTimer = new System.Windows.Threading.DispatcherTimer(
                        System.Windows.Threading.DispatcherPriority.Background)
                    { Interval = TimeSpan.FromMilliseconds(400) };
                    edgeTimer.Tick += (_, _) =>
                    {
                        edgeTimer.Stop();
                        edgePump.Continue = false;
                    };
                    edgeTimer.Start();
                    System.Windows.Threading.Dispatcher.PushFrame(edgePump);
                    edgeTimer.Stop();
                    edge.Stop();
                }
                Check("v18.1 贴着屏幕边缘的卡片也能抓到帧",
                    edgeFrames > 0 && edgeW == 100 && edgeH == 100,
                    $"frames={edgeFrames}, {edgeW}×{edgeH}");

                // ---- v1.19.0：壁纸放置偏移（卡片静态模糊与真实壁纸错位的根因）----
                // Windows 的“填充”不是严格的居中裁切：本机 3440×1440 屏 + 3840×2160 壁纸
                // 实测竖直偏 82px。展开背景早已校准，卡片瓦片没有，于是卡片里的模糊整体错位。
                // 这里钉住三件事：居中裁切的数值、偏移的平移、离谱偏移必须被拒绝。
                var screenRect = new Rect(0, 0, 3440, 1440);
                var centered = WallpaperPlacement.PlaceWith(screenRect, 3840, 2160, default);
                Check("v19 cover 居中：上下各裁 247.5、高 1935",
                    Math.Abs(centered.X) < 0.01 && Math.Abs(centered.Y + 247.5) < 0.01 &&
                    Math.Abs(centered.Width - 3440) < 0.01 &&
                    Math.Abs(centered.Height - 1935) < 0.01,
                    $"({centered.X:0.#},{centered.Y:0.#}) {centered.Width:0.#}×{centered.Height:0.#}");

                var shifted = WallpaperPlacement.PlaceWith(screenRect, 3840, 2160, new Vector(0, 82));
                Check("v19 校准偏移按 DIP 平移到绘制矩形",
                    Math.Abs(shifted.Y - (centered.Y + 82)) < 0.01,
                    $"y={shifted.Y:0.#}（居中 {centered.Y:0.#}）");

                Check("v19 偏移合理性：82px 接受、400px 拒绝",
                    WallpaperPlacement.IsPlausible(new Vector(0, 82), screenRect) &&
                    !WallpaperPlacement.IsPlausible(new Vector(400, 0), screenRect),
                    $"上限={Math.Min(screenRect.Width, screenRect.Height) * 0.25:0}");

                // 持久化：读回后数值不变，schema 升到 13；手改配置写出离谱数值要被钳制。
                var placed = new AppConfig
                {
                    SchemaVersion = 12,
                    WallpaperOffsetY = 83.3,
                    WallpaperOffsetStamp = "stamp-a"
                };
                ConfigService.Normalize(placed);
                Check("v19 偏移随配置持久化",
                    placed.SchemaVersion == 13 && Math.Abs(placed.WallpaperOffsetY - 83.3) < 0.01 &&
                    placed.WallpaperOffsetX == 0 && placed.WallpaperOffsetStamp == "stamp-a",
                    $"({placed.WallpaperOffsetX:0.#},{placed.WallpaperOffsetY:0.#}) '{placed.WallpaperOffsetStamp}'");

                var wild = new AppConfig { WallpaperOffsetX = 99999, WallpaperOffsetY = double.NaN };
                ConfigService.Normalize(wild);
                Check("v19 离谱偏移被钳制/清零",
                    Math.Abs(wild.WallpaperOffsetX - 4096) < 0.01 && wild.WallpaperOffsetY == 0,
                    $"x={wild.WallpaperOffsetX:0.#}, y={wild.WallpaperOffsetY:0.#}");

                // ---- v1.20.0：壁纸层像素源 ----
                // 数据源从「注册表壁纸文件」换成「屏幕真实像素」。
                // 前者在本机实测已证明与屏幕显示不是同一张图，后者逐像素一致。
                int screenW = DesktopBigFolder.Native.NativeMethods.GetSystemMetrics(0);
                int screenH = DesktopBigFolder.Native.NativeMethods.GetSystemMetrics(1);
                var surface = WallpaperSurface.TryCapture(screenW, screenH, out string surfaceReason);
                Check("v20 壁纸层能抓到真实像素",
                    surface is not null && surface.Width == screenW && surface.Height == screenH,
                    surface is null ? $"失败：{surfaceReason}" : $"{surface.Width}×{surface.Height}");

                string fingerprint1 = WallpaperSurface.Fingerprint();
                string fingerprint2 = WallpaperSurface.Fingerprint();
                Check("v20 屏幕指纹可用且稳定",
                    fingerprint1 != "unavailable" && fingerprint1 == fingerprint2,
                    $"{fingerprint1} / {fingerprint2}");

                var tile = GlassBackdropService.Get(AppearanceLimits.DefaultPanelBlurRadius);
                bool hasTile = tile.HasValue && tile.Value.Image is not null;
                Check("v20 玻璃瓦片可由像素源生成",
                    hasTile,
                    hasTile ? $"{tile!.Value.Image.PixelWidth}×{tile.Value.Image.PixelHeight}" : "瓦片为空");

                // 诊断开关（不设置就不跑）：在真实桌面上跑一次完整配准，
                // 用来确认“抓 Progman → 合成预测帧 → 分块配准”这条链路在实机上算得出来。
                // 不能设成常驻断言：桌面被窗口占满时配准本就该失败。
                if (Environment.GetEnvironmentVariable("DESKTOPBIGFOLDER_SELFTEST_PLACEMENT") == "1")
                {
                    bool calibrated = WallpaperPlacement.Ensure(DisplayGeometry.Primary, null);
                    Check("v19 实屏壁纸配准（诊断）", true,
                        $"成功={calibrated}, offset=({WallpaperPlacement.OffsetX:0.#},{WallpaperPlacement.OffsetY:0.#}) DIP");
                }
            }
            catch (Exception ex)
            {
                Check("v18 实时抓帧自测可运行", false, ex.GetType().Name);
            }
        }
        catch (Exception ex)
        {
            Check("v14.1 视觉修正自测可运行", false, ex.GetType().Name);
        }

        // ---- v15：InPlace（桌面真实文件夹）语义 ----
        try
        {
            var sandbox = Path.Combine(Path.GetTempPath(), "dbf-inplace-" + Guid.NewGuid().ToString("N"));
            var vaultRoot = Path.Combine(sandbox, "vault");
            var desktopDir = Path.Combine(sandbox, "desk");
            var backendDir = Path.Combine(desktopDir, "卡");
            Directory.CreateDirectory(vaultRoot);
            Directory.CreateDirectory(backendDir);

            var inVaultPath = Path.Combine(vaultRoot, "a.lnk");
            File.WriteAllText(inVaultPath, "vault");
            var inBackendPath = Path.Combine(backendDir, "b.lnk");
            File.WriteAllText(inBackendPath, "backend");

            var vaultItem = new IconReference
            {
                DisplayName = "a", SourcePath = inVaultPath, VaultRelativePath = inVaultPath,
                Storage = ItemStorage.Vault
            };
            var inPlaceItem = new IconReference
            {
                DisplayName = "b", SourcePath = inBackendPath, VaultRelativePath = inBackendPath,
                Storage = ItemStorage.Vault
            };

            var probe = new VaultService(vaultRoot, requireDesktop: false);
            Check("v15 保管库内路径不算 InPlace", !probe.IsInPlace(vaultItem));
            Check("v15 桌面文件夹内路径算 InPlace", probe.IsInPlace(inPlaceItem));

            // 退出还原必须跳过 InPlace：文件应原地不动。
            var exitFolder = new BigFolderModel { Name = "卡", BackendDirectory = backendDir };
            exitFolder.Items.Add(inPlaceItem);
            probe.RestoreAll(new[] { exitFolder }, keepStorage: true, skipInPlace: true);
            Check("v15 退出时 InPlace 文件不搬动", File.Exists(inBackendPath));

            // 新拖入的桌面项：同卷 rename 进后端目录，绝对路径即 InPlace 标记。
            var dropping = Path.Combine(desktopDir, "c.lnk");
            File.WriteAllText(dropping, "drop");
            var droppingItem = new IconReference { DisplayName = "c", SourcePath = dropping, Storage = ItemStorage.Reference };
            var dropFolder = new BigFolderModel { Name = "卡", BackendDirectory = backendDir };
            bool stored = probe.TryStoreInPlace(dropFolder, droppingItem, out var storeError);
            Check("v15 拖入项搬进桌面文件夹", stored && !File.Exists(dropping) &&
                File.Exists(Path.Combine(backendDir, "c.lnk")), storeError);
            Check("v15 搬入后按 InPlace 识别", probe.IsInPlace(droppingItem));

            // v1.15.1：后端目录必须同时带 Hidden + System。只设 Hidden 时，
            // 资源管理器开「显示隐藏的项目」仍会在桌面上留一个半透明图标（用户反馈）。
            VaultService.ApplyBackendAttributes(backendDir);
            var backendAttrs = new DirectoryInfo(backendDir).Attributes;
            Check("v15.1 卡片目录同时隐藏且标记为系统",
                backendAttrs.HasFlag(FileAttributes.Hidden) && backendAttrs.HasFlag(FileAttributes.System),
                backendAttrs.ToString());

            // v1.15.2：退出时必须能用同一份掩码把两位都清掉。
            // 只清 Hidden 会让目录以「系统文件夹」身份继续隐身——用户退出后依然找不回。
            VaultService.SetBackendHidden(backendDir, false);
            var releasedAttrs = new DirectoryInfo(backendDir).Attributes;
            Check("v15.2 退出可清除后端目录隐身（Hidden 与 System 同清）",
                !releasedAttrs.HasFlag(FileAttributes.Hidden) && !releasedAttrs.HasFlag(FileAttributes.System),
                releasedAttrs.ToString());

            // 迁移函数：把保管库里的项搬进卡片目录，并写 journal / 记住后端目录。
            var migrateSandbox = Path.Combine(Path.GetTempPath(), "dbf-mig-" + Guid.NewGuid().ToString("N"));
            var migrateVault = Path.Combine(migrateSandbox, "vault");
            Directory.CreateDirectory(migrateVault);
            var migrateSource = Path.Combine(migrateVault, "z.lnk");
            File.WriteAllText(migrateSource, "z");
            var migrateFolder = new BigFolderModel { Name = "卡" };
            migrateFolder.Items.Add(new IconReference
            {
                DisplayName = "z", SourcePath = migrateSource, VaultRelativePath = migrateSource,
                Storage = ItemStorage.Vault
            });
            var migrateTarget = Path.Combine(migrateSandbox, "desk", "卡");
            var migrateProbe = new VaultService(migrateVault, requireDesktop: false);
            var migrateJournal = new List<string>();
            int migrated = migrateProbe.MigrateFolderInPlace(migrateFolder, migrateTarget, migrateJournal, out var migrateError);
            Check("v15 迁移搬入 1 项并记录 journal",
                migrated == 1 && migrateJournal.Count == 1 &&
                File.Exists(Path.Combine(migrateTarget, "z.lnk")) && !File.Exists(migrateSource),
                $"moved={migrated} err={migrateError}");
            Check("v15 迁移后路径为绝对路径且记住后端目录",
                Path.IsPathRooted(migrateFolder.Items[0].VaultRelativePath) &&
                string.Equals(migrateFolder.BackendDirectory, migrateTarget, StringComparison.OrdinalIgnoreCase));
            try { Directory.Delete(migrateSandbox, recursive: true); } catch { }

            try { Directory.Delete(sandbox, recursive: true); } catch { }
        }
        catch (Exception ex)
        {
            Check("v15 InPlace 自测可运行", false, ex.GetType().Name);
        }

        lines.Add(failures == 0 ? "SELFTEST_RESULT=PASS" : $"SELFTEST_RESULT=FAIL({failures})");
        var text = string.Join(Environment.NewLine, lines) + Environment.NewLine;
        var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            File.WriteAllText(logPath, text, utf8Bom);
        }
        catch { }

        // CI/受限环境兜底：同时尝试写当前工作目录，便于构建脚本读取；失败不影响退出码。
        try
        {
            File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "selftest.log"), text, utf8Bom);
        }
        catch { }

        return failures == 0 ? 0 : 1;
    }

    /// <summary>
    /// 造一张测试图标（BGRA32，可指定每个像素的颜色/透明度）。
    /// 用于验证“主色提取”和“填充度”这类纯计算，不依赖真实文件。
    /// </summary>
    private static System.Windows.Media.Imaging.BitmapSource CreateTestIcon(
        int size, Func<int, int, System.Windows.Media.Color> colorAt)
    {
        int stride = size * 4;
        var pixels = new byte[stride * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                var color = colorAt(x, y);
                int index = y * stride + x * 4;
                pixels[index] = color.B;      // BGRA
                pixels[index + 1] = color.G;
                pixels[index + 2] = color.R;
                pixels[index + 3] = color.A;
            }
        }
        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(
            size, size, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }
}
