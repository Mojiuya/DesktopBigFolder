// 文件：src\DesktopBigFolder\Services\DesktopInteractionWatcher.cs
// 说明：桌面点击监听（B4），刻意不使用 WH_MOUSE_LL 全局钩子：
//  - 每 120ms 只做一次 GetAsyncKeyState/GetCursorPos/WindowFromPoint 的轻量检查；
//  - 仅在检测到“按下沿”时做后续判断，空闲时 CPU 占用接近零；
//  - 不注入 Explorer、不读取 Explorer 内存。
// 这是为满足“不侵入 Explorer”而接受的少量轮询取舍。
//
// v1.5.0 资源优化：轮询从 DispatcherTimer（UI 线程定时唤醒）改为后台线程
// System.Threading.Timer，避免每 120ms 把 UI 线程叫起来一次（笔记本耗电、抢调度）。
//
// v1.11.0：移除“双击桌面空白处隐藏所有桌面图标”（旧 B6）功能。
// 该功能会改 HKCU 的 Explorer\Advanced\HideIcons 并连带隐藏本工具卡片，
// 既容易被误触（双击桌面很常见），也让“隐藏”语义与收纳功能混淆。
// 现在本类只负责一件事：用户点击本程序窗口以外的区域时，请求收起展开面板。

using System.Windows.Threading;
using DesktopBigFolder.Native;

namespace DesktopBigFolder.Services;

internal sealed class DesktopInteractionWatcher : IDisposable
{
    /// <summary>采样周期；必须小于最短按下持续时间，否则会漏掉“按下沿”。</summary>
    private static readonly TimeSpan Period = TimeSpan.FromMilliseconds(120);

    private readonly Dispatcher _dispatcher;
    private System.Threading.Timer? _timer;
    private bool _lastButtonDown;
    private volatile bool _disposed;

    /// <summary>防重入：Timer 回调可能在上一次未结束时再次排队。</summary>
    private int _inTick;

    /// <summary>运行标记；Timer 回调在后台线程读取，必须 volatile。</summary>
    private volatile bool _running;

    public DesktopInteractionWatcher(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    /// <summary>展开面板处于打开状态时，点击任何外部窗口/桌面即请求收回（B4）。</summary>
    public event Action? OutsideClicked;

    public bool IsRunning => _running;

    public void Start()
    {
        if (_disposed || _running) return;
        _running = true;
        // 立即起一轮，随后按周期重复；回调在线程池线程上执行。
        _timer = new System.Threading.Timer(OnTick, null, TimeSpan.Zero, Period);
    }

    public void Stop()
    {
        _running = false;
        var timer = _timer;
        _timer = null;
        timer?.Dispose();
    }

    private void OnTick(object? state)
    {
        if (_disposed || !_running) return;
        if (Interlocked.Exchange(ref _inTick, 1) == 1) return;
        try
        {
            bool down = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0;
            if (down && !_lastButtonDown)
                OnButtonDown();
            _lastButtonDown = down;
        }
        catch
        {
            // 输入状态查询失败不致命；下一 tick 继续。
        }
        finally
        {
            Interlocked.Exchange(ref _inTick, 0);
        }
    }

    /// <summary>把动作投递回 UI 线程；监视器本身不再占用 UI 线程的定时消息。</summary>
    private void Post(Action action)
    {
        if (_disposed) return;
        try
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Background, action);
        }
        catch (TaskCanceledException) { }
        catch (InvalidOperationException) { }
    }

    private void OnButtonDown()
    {
        if (!NativeMethods.GetCursorPos(out var point)) return;
        var hwnd = NativeMethods.WindowFromPoint(point);
        if (hwnd == IntPtr.Zero) return;

        NativeMethods.GetWindowThreadProcessId(hwnd, out uint processId);
        // 点在自己窗口上：可能是展开面板内部，交给面板自己处理，不在这里收起。
        if (processId == (uint)Environment.ProcessId) return;

        Post(() => OutsideClicked?.Invoke());
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        OutsideClicked = null;
    }
}
