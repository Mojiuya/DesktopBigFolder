// 文件：src\DesktopBigFolder\Models\CardOverlapResolver.cs
// 说明：大文件夹卡片之间“互斥、不允许重叠”的纯几何计算（v1.6.0 需求 3）。
// 只做数学计算，不创建窗口、不读写模型，便于 --selftest 直接验证。

using System.Windows;

namespace DesktopBigFolder.Models;

/// <summary>
/// 卡片互斥布局计算器。
///
/// 需求（v1.6.0）：卡片之间为互斥关系，任何两张卡片都不可以重叠。
/// 实现策略是“最小位移推开”而不是“拒绝移动”：
///  - 拖动时如果新位置压到邻居，卡片沿穿透量最小的方向被推开，用户仍能绕过邻居；
///  - 松手/改行列/新建/启动/分辨率变化后都会再解一次，保证不变量始终成立；
///  - 只平移、不改尺寸，避免缩放中的卡片反复抖动。
///
/// 判定使用卡片**窗口矩形**（含名字行与 6 DIP 透明留白），而不只是卡片可见区域：
/// 名字在卡片下方外部，若只比较可见卡片，两张卡的名字会叠在一起，视觉上仍然重叠。
/// </summary>
public static class CardOverlapResolver
{
    /// <summary>迭代上限：一次推开可能压到第三张卡片，最多连锁处理 8 轮后放弃。</summary>
    private const int MaxPasses = 8;

    /// <summary>浮点容差：小于该值的位移视为“没有移动”，用于提前收敛。</summary>
    private const double Epsilon = 0.01;

    /// <summary>
    /// 两个矩形是否重叠。仅仅相邻（边贴边）不算重叠，所以卡片可以整齐排成一排。
    /// </summary>
    public static bool Overlaps(Rect a, Rect b)
    {
        if (a.Width <= 0 || a.Height <= 0 || b.Width <= 0 || b.Height <= 0) return false;
        return a.Left < b.Right && b.Left < a.Right &&
               a.Top < b.Bottom && b.Top < a.Bottom;
    }

    /// <summary>把矩形钳制在给定区域内；区域比矩形还小时优先保证左上角可见。</summary>
    public static Rect Clamp(Rect rect, Rect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return rect;
        double maxX = Math.Max(bounds.Left, bounds.Right - rect.Width);
        double maxY = Math.Max(bounds.Top, bounds.Bottom - rect.Height);
        return new Rect(
            Math.Clamp(rect.X, bounds.Left, maxX),
            Math.Clamp(rect.Y, bounds.Top, maxY),
            rect.Width,
            rect.Height);
    }

    /// <summary>
    /// 返回一个与 <paramref name="others"/> 互不重叠、且在 <paramref name="bounds"/> 内的矩形。
    /// 无法完全解除重叠时返回尽力而为的结果（不会抛出、不会死循环）。
    /// </summary>
    /// <param name="moving">待定位的卡片窗口矩形（屏幕 DIP）。</param>
    /// <param name="others">其他卡片窗口矩形；调用方负责排除自己。</param>
    /// <param name="bounds">允许放置的区域（工作区已按 16 DIP 边距内缩）。</param>
    public static Rect Resolve(Rect moving, IReadOnlyList<Rect>? others, Rect bounds)
    {
        var result = Clamp(moving, bounds);
        if (others is null || others.Count == 0) return result;

        for (int pass = 0; pass < MaxPasses; pass++)
        {
            Rect? blocker = null;
            foreach (var other in others)
            {
                if (Overlaps(result, other))
                {
                    blocker = other;
                    break;
                }
            }
            if (blocker is null) return result;

            var next = PushOut(result, blocker.Value, bounds);
            if (Math.Abs(next.X - result.X) < Epsilon && Math.Abs(next.Y - result.Y) < Epsilon)
            {
                // 推不动（例如四周都被占满）：保持现状，交给调用方决定，绝不无限循环。
                return result;
            }
            result = next;
        }

        return result;
    }

    /// <summary>
    /// 沿穿透量最小的方向把 <paramref name="moving"/> 推出 <paramref name="blocker"/>。
    /// 四个候选位置里优先选位移最小的；被边界钳制后仍然重叠的候选会被跳过。
    /// </summary>
    private static Rect PushOut(Rect moving, Rect blocker, Rect bounds)
    {
        // 向左：自身右边缘贴住邻居左边缘；向右：自身左边缘贴住邻居右边缘；上下同理。
        double toLeft = blocker.Left - moving.Width - moving.Left;
        double toRight = blocker.Right - moving.Left;
        double toUp = blocker.Top - moving.Height - moving.Top;
        double toDown = blocker.Bottom - moving.Top;

        var options = new (double Cost, Rect Rect)[]
        {
            (Math.Abs(toLeft), new Rect(moving.Left + toLeft, moving.Top, moving.Width, moving.Height)),
            (Math.Abs(toRight), new Rect(moving.Left + toRight, moving.Top, moving.Width, moving.Height)),
            (Math.Abs(toUp), new Rect(moving.Left, moving.Top + toUp, moving.Width, moving.Height)),
            (Math.Abs(toDown), new Rect(moving.Left, moving.Top + toDown, moving.Width, moving.Height))
        };

        foreach (var option in options.OrderBy(o => o.Cost))
        {
            var clamped = Clamp(option.Rect, bounds);
            if (!Overlaps(clamped, blocker)) return clamped;
        }

        return moving;
    }
}
