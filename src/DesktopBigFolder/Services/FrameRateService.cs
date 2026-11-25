// 文件：src\DesktopBigFolder\Services\FrameRateService.cs
// 说明：v1.8.0 让 UI 动画的采样帧率跟随显示器刷新率；v1.9.0 起固定按“面板最高刷新率”。

using System.Windows.Media.Animation;

namespace DesktopBigFolder.Services;

/// <summary>
/// 动画帧率策略（v1.9.0 修订）。
///
/// 背景：WPF 动画的采样默认被 <c>Timeline.DesiredFrameRate</c> 钳在 60fps，
/// 在 120/144/165Hz 屏上表现为“动画按 60fps 步进”，快速放大的瓦片会出现明显台阶感。
///
/// v1.8.0 的做法是读“当前刷新率”并照抄。问题出在 Windows 11 的**动态刷新率（DRR）**：
/// 桌面静止时面板会自己降到 60Hz，读到的就是 60 —— 一台 165Hz 的机器反而按 60fps 做动画，
/// 手感比不开 DRR 时更差。
///
/// v1.9.0 改为：
///   1. 取“当前刷新率”和“该分辨率下支持的最高刷新率”，**用最高的那个**；
///   2. 采样下限抬到 60fps：低于 60 的采样在任何动画里都能看出来，而采样率高一点
///      只是多画几帧、不会让动画变快（时长由 Duration 决定）；
///   3. 上限 240fps：再高的刷新率对 200–340ms 的短动画没有可见收益，只会增加功耗。
/// 探测失败时退回 60，保证行为可预测。
/// </summary>
internal static class FrameRateService
{
    /// <summary>采样下限：即使显示器/DRR 只有 30Hz，动画仍按 60fps 采样（不掉帧感）。</summary>
    private const int MinFps = 60;

    /// <summary>上限：再高的刷新率对短动画没有可见收益。</summary>
    private const int MaxFps = 240;

    private static int _fps = 60;
    private static int _currentHz = 60;
    private static int _maxHz = 60;
    private static bool _detected;

    /// <summary>当前使用的目标帧率（Hz）。</summary>
    public static int Fps => _fps;

    /// <summary>探测到的“当前刷新率”（开了 DRR 时可能远低于面板能力）。</summary>
    public static int CurrentHz => _currentHz;

    /// <summary>探测到的“面板最高刷新率”。</summary>
    public static int MaxHz => _maxHz;

    /// <summary>
    /// 探测刷新率并记录。可重复调用（显示器热插拔/切换刷新率后由 App 再调一次）。
    /// 只在数值真的变化时写日志，避免每次展开都刷一条重复记录。
    /// </summary>
    public static int Detect()
    {
        _currentHz = DisplayGeometry.DetectRefreshRate();
        _maxHz = DisplayGeometry.DetectMaxRefreshRate();
        int target = Math.Clamp(Math.Max(_currentHz, _maxHz), MinFps, MaxFps);
        bool changed = !_detected || target != _fps;
        _fps = target;
        _detected = true;
        if (changed)
        {
            LogService.Info($"动画帧率：当前 {_currentHz}Hz / 面板最高 {_maxHz}Hz → 按 {_fps}fps 采样" +
                            (target > _currentHz ? "（动态刷新率降频时仍保持满帧）" : string.Empty));
        }
        return _fps;
    }

    /// <summary>确保已探测过（首次使用时懒加载，避免启动早期读不到 DC）。</summary>
    public static int EnsureDetected()
    {
        if (!_detected) Detect();
        return _fps;
    }

    /// <summary>把目标帧率写到一条时间线（动画/Storyboard 均可）。</summary>
    public static T Apply<T>(T timeline) where T : Timeline
    {
        if (timeline is null) return timeline!;
        try
        {
            timeline.SetValue(Timeline.DesiredFrameRateProperty, EnsureDetected());
        }
        catch
        {
            // 设置了也不影响正确性：失败时退回 WPF 默认的 60fps 采样。
        }
        return timeline;
    }
}
