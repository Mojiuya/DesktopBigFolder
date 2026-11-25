// 文件：src\DesktopBigFolder\Services\SnapService.cs
// 说明：N1 的吸附计算。拖动卡片内部空白处时，把卡片左/右/上/下边与其他卡片边、
// 工作区边缘、桌面图标网格对齐；阈值 10 DIP，按住 Alt 由调用方传入 disableSnap。
// 该类只做纯计算，不创建窗口、不订阅事件，便于 --selftest 直接验证。

using System.Windows;

namespace DesktopBigFolder.Services;

/// <summary>一次吸附结果；Guide 为屏幕 DIP 坐标，null 表示该方向没有吸附。</summary>
public sealed record SnapResult(double X, double Y, double? VerticalGuide, double? HorizontalGuide);

/// <summary>
/// 卡片移动吸附计算器（N1）。
/// 取舍：桌面图标网格没有公开的精确 API，这里使用 96 DIP 的保守网格；
/// 只作为“辅助对齐”，不改变 Explorer 的图标布局。
/// </summary>
public static class SnapCalculator
{
    /// <summary>吸附阈值（DIP），Q2 默认 10px。</summary>
    public const double Threshold = 10;

    /// <summary>卡片与工作区边缘保留的最小可见边距（DIP）。</summary>
    public const double WorkAreaMargin = 16;

    /// <summary>桌面图标网格的估算步长（DIP）。</summary>
    public const double DesktopGridStep = 96;

    /// <summary>
    /// 计算吸附后的位置。
    /// </summary>
    /// <param name="rect">当前拖动中的卡片矩形（屏幕 DIP）。</param>
    /// <param name="otherCards">其他卡片矩形（屏幕 DIP），不包含自己。</param>
    /// <param name="workArea">当前显示器工作区（屏幕 DIP）。</param>
    /// <param name="disableSnap">Alt 临时关闭吸附时为 true。</param>
    public static SnapResult Snap(Rect rect, IEnumerable<Rect> otherCards, Rect workArea, bool disableSnap)
    {
        double x = rect.X;
        double y = rect.Y;
        double? verticalGuide = null;
        double? horizontalGuide = null;

        if (!disableSnap)
        {
            var xCandidates = new List<(double Delta, double Guide)>();
            var yCandidates = new List<(double Delta, double Guide)>();

            foreach (var other in otherCards)
            {
                AddCandidate(xCandidates, other.Left - rect.Left, other.Left);   // 左边对左边
                AddCandidate(xCandidates, other.Right - rect.Right, other.Right); // 右边对右边
                AddCandidate(xCandidates, other.Right - rect.Left, other.Right);  // 紧贴右侧
                AddCandidate(xCandidates, other.Left - rect.Right, other.Left);   // 紧贴左侧
                AddCandidate(yCandidates, other.Top - rect.Top, other.Top);
                AddCandidate(yCandidates, other.Bottom - rect.Bottom, other.Bottom);
                AddCandidate(yCandidates, other.Bottom - rect.Top, other.Bottom);
                AddCandidate(yCandidates, other.Top - rect.Bottom, other.Top);
            }

            // 工作区四边（保留 16 DIP 可见边距）。
            double leftLimit = workArea.Left + WorkAreaMargin;
            double rightLimit = workArea.Right - WorkAreaMargin;
            double topLimit = workArea.Top + WorkAreaMargin;
            double bottomLimit = workArea.Bottom - WorkAreaMargin;
            AddCandidate(xCandidates, leftLimit - rect.Left, leftLimit);
            AddCandidate(xCandidates, rightLimit - rect.Right, rightLimit);
            AddCandidate(yCandidates, topLimit - rect.Top, topLimit);
            AddCandidate(yCandidates, bottomLimit - rect.Bottom, bottomLimit);

            // 桌面图标网格：只对左上角做网格吸附，避免四个边同时争抢。
            double gridX = workArea.Left + Math.Round((rect.Left - workArea.Left) / DesktopGridStep) * DesktopGridStep;
            double gridY = workArea.Top + Math.Round((rect.Top - workArea.Top) / DesktopGridStep) * DesktopGridStep;
            AddCandidate(xCandidates, gridX - rect.Left, gridX);
            AddCandidate(yCandidates, gridY - rect.Top, gridY);

            var bestX = xCandidates.Where(c => Math.Abs(c.Delta) <= Threshold)
                .OrderBy(c => Math.Abs(c.Delta)).FirstOrDefault();
            var bestY = yCandidates.Where(c => Math.Abs(c.Delta) <= Threshold)
                .OrderBy(c => Math.Abs(c.Delta)).FirstOrDefault();

            // FirstOrDefault 对值元组返回 (0,0)，需结合候选集合判断是否真的存在吸附。
            if (xCandidates.Any(c => Math.Abs(c.Delta) <= Threshold))
            {
                x += bestX.Delta;
                verticalGuide = bestX.Guide;
            }
            if (yCandidates.Any(c => Math.Abs(c.Delta) <= Threshold))
            {
                y += bestY.Delta;
                horizontalGuide = bestY.Guide;
            }
        }

        // 无论是否吸附，都钳制回工作区可见范围，防止拖到屏幕外。
        double maxX = Math.Max(workArea.Left + WorkAreaMargin, workArea.Right - rect.Width - WorkAreaMargin);
        double maxY = Math.Max(workArea.Top + WorkAreaMargin, workArea.Bottom - rect.Height - WorkAreaMargin);
        double clampedX = Math.Clamp(x, workArea.Left + WorkAreaMargin, maxX);
        double clampedY = Math.Clamp(y, workArea.Top + WorkAreaMargin, maxY);
        if (Math.Abs(clampedX - x) > 0.01) verticalGuide = null;
        if (Math.Abs(clampedY - y) > 0.01) horizontalGuide = null;

        return new SnapResult(clampedX, clampedY, verticalGuide, horizontalGuide);
    }

    private static void AddCandidate(List<(double Delta, double Guide)> list, double delta, double guide)
    {
        if (double.IsFinite(delta)) list.Add((delta, guide));
    }
}
