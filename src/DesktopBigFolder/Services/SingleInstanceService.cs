// 文件：src\DesktopBigFolder\Services\SingleInstanceService.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows.Threading;

namespace DesktopBigFolder.Services;

/// <summary>
/// 单实例与本地 IPC。用于：
///  - 右键菜单“新建大文件夹”在已运行时把命令送到现有进程；
///  - 安装器/卸载器发送 --shutdown 让托盘进程干净退出；
///  - 第二次启动只唤醒现有实例，不创建第二个托盘图标。
/// 仅命名管道本机通信，不监听网络。
/// </summary>
internal sealed class SingleInstanceService : IDisposable
{
    public const string MutexName = @"Local\DesktopBigFolder.SingleInstance.v1";
    public const string PipeName = "DesktopBigFolder.Ipc.v1";

    private readonly Mutex _mutex;
    private bool _disposed;

    public bool IsFirstInstance { get; }

    public SingleInstanceService()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        IsFirstInstance = createdNew;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (IsFirstInstance) _mutex.ReleaseMutex();
        }
        catch { }
        _mutex.Dispose();
    }
}

/// <summary>命名管道服务端；命令必须在白名单内。</summary>
internal sealed class IpcServer : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly Dispatcher _dispatcher;
    private readonly Task _loop;
    private bool _disposed;

    public IpcServer(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _loop = Task.Run(RunAsync);
    }

    public event Action<string>? CommandReceived;

    private async Task RunAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    SingleInstanceService.PipeName,
                    PipeDirection.InOut,
                    4,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                var line = await reader.ReadLineAsync().ConfigureAwait(false);
                var command = line?.Trim() ?? string.Empty;

                if (IsAllowed(command))
                {
                    _ = _dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!_disposed) CommandReceived?.Invoke(command);
                    }));
                    try
                    {
                        var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                        await writer.WriteLineAsync("ok").ConfigureAwait(false);
                    }
                    catch { }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!_cts.IsCancellationRequested)
                {
                    LogService.Warn($"IPC 服务端异常，将重建管道：{ex.GetType().Name}");
                    try { await Task.Delay(300, _cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
            finally
            {
                try { server?.Dispose(); } catch { }
            }
        }
    }

    private static bool IsAllowed(string command)
        => command is "new-folder" or "new-folder-at-cursor" or "toggle" or "shutdown" or "activate" or "expand";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _loop.Wait(1500); } catch { }
        _cts.Dispose();
    }
}

/// <summary>命名管道客户端；连接失败即视为没有现有实例。</summary>
internal static class IpcClient
{
    public static bool Send(string command, int timeoutMilliseconds = 1500)
    {
        try
        {
            using var client = new NamedPipeClientStream(
                ".", SingleInstanceService.PipeName, PipeDirection.InOut, PipeOptions.None);
            client.Connect(timeoutMilliseconds);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            writer.WriteLine(command);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 发送命令并等待服务端应答。用于 shutdown：只有真正收到 "ok" 才说明对方已受理，
    /// 仅 "写成功" 不能证明命令被执行（管道可能已断开但写入缓冲仍成功）。
    /// </summary>
    public static bool SendAndWaitAck(string command, int timeoutMilliseconds = 2000)
    {
        try
        {
            using var client = new NamedPipeClientStream(
                ".", SingleInstanceService.PipeName, PipeDirection.InOut, PipeOptions.None);
            client.Connect(timeoutMilliseconds);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            writer.WriteLine(command);

            // 应答读取同样受超时约束，避免残留实例卡死时把本进程一起拖住。
            var readTask = Task.Run(() =>
            {
                using var reader = new StreamReader(client, Encoding.UTF8, false, 1024, leaveOpen: true);
                return reader.ReadLine();
            });
            return readTask.Wait(timeoutMilliseconds) &&
                   string.Equals(readTask.Result?.Trim(), "ok", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// 退出协作：等待同名的其它实例结束，超时后强制终止。
/// 背景（缺陷修复）：安装器/卸载器调用 <c>--shutdown</c> 时只等待"本进程"退出，
/// 而本进程过去在发出 IPC 后立刻自退，旧实例此时仍在还原保管库，
/// 安装器便在新旧进程并行期间覆盖文件，触发"请先终止这些进程"提示。
/// 这里改为：发命令 → 轮询等待旧实例真正消失 → 仍存在才强杀。
/// 强杀会跳过保管库还原，所以卸载流程必须在强杀之后补一次 <c>--restore-vault</c>。
/// </summary>
internal static class ProcessShutdown
{
    /// <summary>主程序文件名（不含扩展名）；单文件发布后进程名与此一致。</summary>
    private const string ProcessName = "DesktopBigFolder";

    /// <summary>
    /// 等待除自身以外的同名实例全部退出。
    /// </summary>
    /// <param name="timeout">最长等待时间；到时仍存活则逐个强杀。</param>
    /// <param name="forceKill">超时后是否强杀；false 时仅返回剩余数量供调用方判断。</param>
    /// <returns>清理结束后仍存活的实例数量。</returns>
    public static int WaitForOthers(TimeSpan timeout, bool forceKill = true)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var remaining = FindOthers();
            if (remaining.Count == 0) return 0;
            if (DateTime.UtcNow >= deadline)
            {
                if (!forceKill) return remaining.Count;
                ForceKill(remaining);
                // 强杀后再确认一次，给系统一点回收句柄的时间。
                Thread.Sleep(300);
                return FindOthers().Count;
            }
            Thread.Sleep(250);
        }
    }

    /// <summary>查找同名的其它进程，排除本进程，避免把自己算进"残留"。</summary>
    private static List<Process> FindOthers()
    {
        var result = new List<Process>();
        try
        {
            foreach (var process in Process.GetProcessesByName(ProcessName))
            {
                try
                {
                    if (process.Id == Environment.ProcessId)
                    {
                        process.Dispose();
                        continue;
                    }
                    // 已被回收的进程访问 HasExited 会抛异常，视为不存在。
                    if (process.HasExited)
                    {
                        process.Dispose();
                        continue;
                    }
                    result.Add(process);
                }
                catch
                {
                    try { process.Dispose(); } catch { }
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"枚举残留实例失败：{ex.GetType().Name}");
        }
        return result;
    }

    /// <summary>
    /// 等待指定进程退出（不主动杀它）。
    /// 用于“提权实例通过资源管理器重定向启动普通权限实例”的场景：
    /// 旧实例正在还原保管库并释放单实例互斥体，新实例必须先等它走完，
    /// 否则新实例会判定“已有实例”而转发后自行退出，用户看到的就是程序没起来。
    /// </summary>
    /// <returns>进程已退出（或本来就不存在）返回 true；超时仍存活返回 false。</returns>
    public static bool WaitForProcess(int processId, TimeSpan timeout)
    {
        if (processId <= 0 || processId == Environment.ProcessId) return true;

        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                if (process.HasExited) return true;
            }
            catch (ArgumentException)
            {
                // GetProcessById 找不到该 Id：进程已经退出。
                return true;
            }
            catch
            {
                // 其它异常（权限变化等）不阻塞启动，交给单实例逻辑处理。
                return true;
            }

            if (DateTime.UtcNow >= deadline) return false;
            Thread.Sleep(100);
        }
    }

    /// <summary>
    /// 强制终止残留实例。先尝试 CloseMainWindow 让程序有机会走正常退出，
    /// 短暂等待后才 Kill，尽量保留保管库还原的机会。
    /// </summary>
    private static void ForceKill(List<Process> processes)
    {
        foreach (var process in processes)
        {
            try
            {
                if (process.HasExited) continue;
                process.CloseMainWindow();
            }
            catch { }
        }

        Thread.Sleep(800);

        foreach (var process in processes)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    LogService.Warn($"已强制终止残留实例：PID {process.Id}");
                }
            }
            catch (Exception ex)
            {
                LogService.Warn($"强制终止残留实例失败：PID {process.Id}；{ex.GetType().Name}");
            }
            finally
            {
                try { process.Dispose(); } catch { }
            }
        }
    }
}
