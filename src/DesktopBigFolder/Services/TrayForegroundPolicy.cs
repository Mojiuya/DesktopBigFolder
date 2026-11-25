// 文件：src\DesktopBigFolder\Services\TrayForegroundPolicy.cs
// 说明：托盘菜单“前台窗口是否已切到别的程序”的判定逻辑。
// 抽成纯函数的原因：这段逻辑曾经因为一句“前台不是本进程就关菜单”把所有弹出菜单
// 在 120ms 内全部收掉（WPF 弹出层是 WS_EX_NOACTIVATE 的，根本不抢前台），
// 属于只有真实交互才能发现的回归。独立成纯函数后可以被自测永久覆盖。

using System;

namespace DesktopBigFolder.Services;

/// <summary>
/// 托盘菜单的前台切换判定（纯逻辑，不做任何 Win32 调用）。
/// </summary>
internal static class TrayForegroundPolicy
{
    /// <summary>
    /// 判断前台窗口是否已经从“打开菜单时的那一个”切换到了**另一个程序的窗口**。
    ///
    /// 判定规则：
    ///  - 前台窗口未知（句柄为 0）→ 不算切走（保守，宁可让菜单多留一会儿）；
    ///  - 前台窗口就是打开菜单时的那一个 → 不算切走。这是托盘场景的正常状态：
    ///    WPF 弹出菜单不抢前台，前台始终是任务栏（explorer），菜单本身没问题；
    ///  - 前台窗口属于本进程（菜单、子菜单、卡片、工具提示）→ 不算切走；
    ///  - 前台窗口与基线窗口属于同一个进程（任务栏 ↔ 桌面都属 explorer）→ 不算切走；
    ///  - 其余情况才认为用户切到了别的程序，需要收起菜单。
    /// </summary>
    /// <param name="foreground">当前前台窗口句柄。</param>
    /// <param name="baseline">打开菜单时记录的前台窗口句柄。</param>
    /// <param name="selfProcessId">本进程 Id。</param>
    /// <param name="processOf">把窗口句柄映射为进程 Id 的函数；取不到时返回 0。</param>
    public static bool HasSwitchedAway(
        IntPtr foreground, IntPtr baseline, int selfProcessId, Func<IntPtr, int> processOf)
    {
        if (foreground == IntPtr.Zero) return false;
        if (foreground == baseline) return false;

        var foregroundPid = SafeProcessOf(foreground, processOf);

        // 连前台窗口属于哪个进程都问不出来时保守处理：不关闭菜单。
        if (foregroundPid == 0) return false;
        if (foregroundPid == selfProcessId) return false;

        var baselinePid = SafeProcessOf(baseline, processOf);
        if (baselinePid != 0 && foregroundPid == baselinePid) return false;

        return true;
    }

    private static int SafeProcessOf(IntPtr hwnd, Func<IntPtr, int> processOf)
    {
        try
        {
            return processOf(hwnd);
        }
        catch
        {
            return 0;
        }
    }
}
