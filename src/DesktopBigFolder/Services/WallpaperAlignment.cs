// 文件：src\DesktopBigFolder\Services\WallpaperAlignment.cs
// 说明：v1.11.0 壁纸放置校准。
//
//       背景：展开视图的模糊背景是“按壁纸自己合成一张整屏图再模糊”。此前用
//       UniformToFill（等比铺满、居中裁切）来模拟 Windows 的“填充”模式。但在
//       超宽屏 + 16:9 原图（如 3440×1440 屏 + 3840×2160 壁纸）这类组合下，系统实际
//       放置与“居中裁切”存在固定偏移（实测约 +82 物理像素），于是模糊层与真实壁纸错位。
//
//       做法：抓一张“真实桌面”的像素，与“自己合成的预测帧”做配准，求出平移量并应用到合成里。
//       这样不必去猜系统/第三方壁纸软件的排布规则，任何机器、任何壁纸样式都能自动对齐。
//
//       v1.11.0 第二轮：改为**分块配准 + 投票**。
//       桌面常常开着窗口，整屏配准会被窗口内容带偏。把屏幕切成 4×3 块分别配准，
//       只要有一块是纯壁纸就能给出可信偏移；多块结果取众数，进一步压制偶然误配。
//       全部块都不可信时返回 (0,0)，与旧行为一致——绝不比现在更差。

using System.Windows;

namespace DesktopBigFolder.Services;

/// <summary>壁纸放置校准：估计“自己合成的位置”与“系统实际显示的位置”之间的平移量。</summary>
internal static class WallpaperAlignment
{
    /// <summary>分块数：横向 4 块、纵向 3 块。</summary>
    private const int BlocksX = 4;
    private const int BlocksY = 3;

    /// <summary>每块内部的采样网格（8×6 = 48 点）。</summary>
    private const int BlockGridX = 8;
    private const int BlockGridY = 6;

    /// <summary>单块可用的最少采样点；低于它就跳过该块（多半被卡片/窗口盖满）。</summary>
    private const int MinBlockPoints = 10;

    /// <summary>
    /// 可接受的最佳匹配质量（三通道差的中位数）。正确对齐通常在 3–10；
    /// v1.19.0 改用中位数后阈值收紧到 14：超过它多半是“平滑区域凑出来的假最小值”。
    /// </summary>
    private const int MaxAcceptableScore = 14;

    /// <summary>
    /// v1.19.0：至少要有这么多块给出同一个偏移才采信。
    /// 单块命中极可能是平滑区域在错误偏移上的偶然匹配。
    /// </summary>
    private const int MinVotes = 2;

    /// <summary>
    /// 估计 actual 相对 predicted 的偏移（单位：predicted 的像素，即 work 像素）。
    /// 返回 (0,0) 表示无法可靠估计。
    /// </summary>
    /// <param name="predicted">自己合成的整屏帧（BGRA），尺寸 pw×ph。</param>
    /// <param name="actual">真实桌面截图（BGRA），尺寸 aw×ah；通常是物理像素。</param>
    /// <param name="maxShiftX">水平搜索半径（predicted 像素）。</param>
    /// <param name="maxShiftY">垂直搜索半径（predicted 像素）。</param>
    /// <param name="excludeWorkRects">需要排除的矩形（predicted 像素坐标），通常是卡片自身。</param>
    public static (int Dx, int Dy) Estimate(
        byte[] predicted, int pw, int ph,
        byte[] actual, int aw, int ah,
        int maxShiftX, int maxShiftY,
        IReadOnlyList<Rect>? excludeWorkRects = null)
    {
        if (predicted is null || actual is null) return (0, 0);
        if (pw < 32 || ph < 32 || aw < 32 || ah < 32) return (0, 0);
        if (predicted.Length < pw * ph * 4 || actual.Length < aw * ah * 4) return (0, 0);

        double sx = (double)aw / pw;
        double sy = (double)ah / ph;

        // key = (dx, dy)，value = (票数, 该候选中的最好匹配质量)
        var votes = new Dictionary<(int Dx, int Dy), (int Count, long Score)>();

        for (int by = 0; by < BlocksY; by++)
        {
            for (int bx = 0; bx < BlocksX; bx++)
            {
                var points = CollectBlockPoints(pw, ph, bx, by, excludeWorkRects);
                if (points.Count < MinBlockPoints) continue;

                var (dx, dy, best, zero) = Search(
                    predicted, pw, actual, aw, ah, points, sx, sy, maxShiftX, maxShiftY);

                // 该块必须“明显改善”，而且绝对质量达标，才算一次有效投票。
                if (best >= zero * 7 / 10 || best > MaxAcceptableScore) continue;

                var key = (dx, dy);
                if (votes.TryGetValue(key, out var existing))
                    votes[key] = (existing.Count + 1, Math.Min(existing.Score, best));
                else
                    votes[key] = (1, best);
            }
        }

        if (votes.Count == 0) return (0, 0);

        // 票数最多者胜；平票时取匹配质量更好的。
        var winner = new KeyValuePair<(int Dx, int Dy), (int Count, long Score)>((0, 0), (0, long.MaxValue));
        foreach (var pair in votes)
        {
            if (pair.Value.Count > winner.Value.Count ||
                (pair.Value.Count == winner.Value.Count && pair.Value.Score < winner.Value.Score))
                winner = pair;
        }

        // v1.19.0：至少两块独立命中才采信。
        // 单块就能给出“最优解”的情况，多半是平滑区域（雪地、纯色背景）在错误偏移上
        // 也能匹配——实测这样会算出偏 40px 的结果，比不校准更糟。
        if (winner.Value.Count < MinVotes) return (0, 0);

        // 并且匹配质量要足够好：中位数差值 ≤ 该阈值才算“真的对上了”。
        if (winner.Value.Score > MaxAcceptableScore) return (0, 0);

        return winner.Key;
    }

    /// <summary>收集某一块内的采样点（块内均匀网格），排除卡片等自身窗口。</summary>
    private static List<(int X, int Y)> CollectBlockPoints(
        int width, int height, int blockX, int blockY, IReadOnlyList<Rect>? exclude)
    {
        var points = new List<(int X, int Y)>(BlockGridX * BlockGridY);

        int left = blockX * width / BlocksX;
        int top = blockY * height / BlocksY;
        int right = (blockX + 1) * width / BlocksX;
        int bottom = (blockY + 1) * height / BlocksY;

        for (int gy = 0; gy < BlockGridY; gy++)
        {
            for (int gx = 0; gx < BlockGridX; gx++)
            {
                // 取单元中心，避免总是撞在整百分比边界上。
                int x = left + (2 * gx + 1) * (right - left) / (2 * BlockGridX);
                int y = top + (2 * gy + 1) * (bottom - top) / (2 * BlockGridY);
                if (x < 0 || y < 0 || x >= width || y >= height) continue;
                if (exclude is not null && IsExcluded(x, y, exclude)) continue;
                points.Add((x, y));
            }
        }
        return points;
    }

    private static bool IsExcluded(int x, int y, IReadOnlyList<Rect> rects)
    {
        foreach (var r in rects)
        {
            if (x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom) return true;
        }
        return false;
    }

    /// <summary>在给定采样点上做粗搜 + 细搜，返回最佳偏移、其得分，以及“零偏移”的得分。</summary>
    private static (int Dx, int Dy, long Best, long Zero) Search(
        byte[] predicted, int pw,
        byte[] actual, int aw, int ah,
        List<(int X, int Y)> points,
        double sx, double sy,
        int maxShiftX, int maxShiftY)
    {
        int bestDx = 0, bestDy = 0;
        long bestScore = long.MaxValue;

        for (int dy = -maxShiftY; dy <= maxShiftY; dy += 6)
        {
            for (int dx = -maxShiftX; dx <= maxShiftX; dx += 6)
            {
                long score = Score(predicted, pw, actual, aw, ah, points, dx, dy, sx, sy);
                if (score < bestScore)
                {
                    bestScore = score;
                    bestDx = dx;
                    bestDy = dy;
                }
            }
        }

        for (int dy = bestDy - 5; dy <= bestDy + 5; dy++)
        {
            for (int dx = bestDx - 5; dx <= bestDx + 5; dx++)
            {
                long score = Score(predicted, pw, actual, aw, ah, points, dx, dy, sx, sy);
                if (score < bestScore)
                {
                    bestScore = score;
                    bestDx = dx;
                    bestDy = dy;
                }
            }
        }

        long zero = Score(predicted, pw, actual, aw, ah, points, 0, 0, sx, sy);
        return (bestDx, bestDy, bestScore, zero);
    }

    /// <summary>
    /// 按给定偏移计算预测帧与实际桌面的通道差，取**中位数**。
    ///
    /// v1.19.0：原来是平均值。平均值的问题是只要块里有一部分被窗口/卡片盖住，
    /// 那一小片的高误差就会把整块的得分拉爆，导致“桌面开着窗口就校准失败”。
    /// 改成中位数后，块里只要超过一半的采样点落在真壁纸上，结果就仍然可信——
    /// 这正是用户常见的使用状态（背景大窗口 + 右侧卡片）。
    /// </summary>
    private static long Score(
        byte[] predicted, int pw,
        byte[] actual, int aw, int ah,
        List<(int X, int Y)> points, int dx, int dy,
        double sx, double sy)
    {
        Span<int> diffs = stackalloc int[Math.Max(1, points.Count)];
        int used = 0;
        foreach (var (x, y) in points)
        {
            int ax = (int)((x + dx) * sx);
            int ay = (int)((y + dy) * sy);
            if (ax < 0 || ay < 0 || ax >= aw || ay >= ah) continue;

            int pi = (y * pw + x) * 4;
            int ai = (ay * aw + ax) * 4;
            diffs[used++] = Math.Abs(predicted[pi] - actual[ai])
                          + Math.Abs(predicted[pi + 1] - actual[ai + 1])
                          + Math.Abs(predicted[pi + 2] - actual[ai + 2]);
        }
        if (used < points.Count / 2) return long.MaxValue;

        var sample = diffs[..used];
        sample.Sort();
        return sample[used / 2];
    }

    /// <summary>把 work 像素偏移换算成 DIP 偏移（供 <c>BuildFrame</c> 直接使用）。</summary>
    public static Vector ToDip(int dx, int dy, Rect boundsDip, int workWidth, int workHeight)
    {
        if (workWidth <= 0 || workHeight <= 0 || boundsDip.Width <= 0 || boundsDip.Height <= 0)
            return new Vector(0, 0);
        return new Vector(
            dx * boundsDip.Width / workWidth,
            dy * boundsDip.Height / workHeight);
    }
}
