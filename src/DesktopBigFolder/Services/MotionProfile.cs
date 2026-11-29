// 文件：src\DesktopBigFolder\Services\MotionProfile.cs
// 说明：v1.17.0 全局动效开关（托盘「关闭所有动效」）。

namespace DesktopBigFolder.Services;

/// <summary>
/// 全局动效开关。UI 层每个动画入口先问一句 <see cref="Enabled"/>，
/// 关掉时直接落到最终状态，不创建 Storyboard / DoubleAnimation。
///
/// 为什么用一个静态开关而不是逐层传参：动画散在卡片、展开面板、翻页三处，
/// 逐层传参会把「外观配置」穿进每个控件的构造函数；这里只是一个进程内的只读标志，
/// 由 App 在启动与托盘切换时写入，读取都在 UI 线程，不需要锁。
///
/// 边界：拖动时的幽灵图标跟随、悬停高亮、菜单展开属于**即时反馈**，不在此列。
/// </summary>
public static class MotionProfile
{
    /// <summary>true = 播放动效（默认）；false = 所有过渡直接落位。</summary>
    public static bool Enabled { get; private set; } = true;

    /// <summary>设置开关；返回是否发生了变化（调用方据此决定要不要重绘）。</summary>
    public static bool SetEnabled(bool enabled)
    {
        if (Enabled == enabled) return false;
        Enabled = enabled;
        return true;
    }
}
