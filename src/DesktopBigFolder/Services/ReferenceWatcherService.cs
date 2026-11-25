// 文件：src\DesktopBigFolder\Services\ReferenceWatcherService.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.IO;
using System.Windows.Threading;
using DesktopBigFolder.Models;

namespace DesktopBigFolder.Services;

/// <summary>
/// 事件驱动的引用失效监听（D4/E1）。
///
/// 设计取舍：
///  - 不使用高频轮询；只为“源文件所在目录”和“目标所在目录”各建一个 FileSystemWatcher；
///  - 目录去重，最多 48 个，避免句柄耗尽；
///  - 事件用 800ms 单 Timer 合并，回调最多每 800ms 一次；
///  - Explorer 重启不会导致监听器泄漏：App 重建时调用 Rebuild，Dispose 对称注销。
/// </summary>
internal sealed class ReferenceWatcherService : IDisposable
{
    private const int MaxWatchers = 48;
    private const int DebounceMilliseconds = 800;

    private readonly object _gate = new();
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly Dispatcher _dispatcher;
    private System.Threading.Timer? _debounce;
    private bool _disposed;
    private int _pending;

    public ReferenceWatcherService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    /// <summary>引用可能变化时触发；始终回到 UI Dispatcher。</summary>
    public event Action? Changed;

    /// <summary>根据当前引用重建监听集合。旧 watcher 会先完整释放。</summary>
    public void Rebuild(IEnumerable<BigFolderModel> folders)
    {
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var watcher in _watchers)
                DisposeWatcher(watcher);
            _watchers.Clear();

            var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in folders)
            {
                foreach (var item in folder.Items)
                {
                    AddDirectory(directories, item.SourcePath);
                    AddDirectory(directories, item.TargetPath);
                    AddProgramParent(directories, item.TargetPath);
                    if (directories.Count >= MaxWatchers) break;
                }
                if (directories.Count >= MaxWatchers) break;
            }

            foreach (var dir in directories)
            {
                try
                {
                    var watcher = new FileSystemWatcher(dir)
                    {
                        IncludeSubdirectories = false,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                                       NotifyFilters.LastWrite | NotifyFilters.Size,
                        InternalBufferSize = 16 * 1024,
                        EnableRaisingEvents = true
                    };
                    watcher.Created += OnChanged;
                    watcher.Deleted += OnChanged;
                    watcher.Changed += OnChanged;
                    watcher.Renamed += OnRenamed;
                    watcher.Error += OnError;
                    _watchers.Add(watcher);
                }
                catch (Exception ex)
                {
                    LogService.Warn($"无法监听目录（将退化为按需校验）：{dir}；{ex.GetType().Name}");
                }
            }
        }
    }

    private static void AddDirectory(HashSet<string> set, string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        try
        {
            var directory = Path.GetDirectoryName(filePath);
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;
            // 根目录范围过大，不监听；根目录下的引用仍会在展开/启动时校验。
            var root = Path.GetPathRoot(directory);
            if (string.Equals(directory.TrimEnd(Path.DirectorySeparatorChar),
                    root?.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                return;
            set.Add(directory);
        }
        catch
        {
            // 路径异常时跳过监听，不影响主流程。
        }
    }

    /// <summary>
    /// 额外监听 Program Files / LocalAppData\Programs 下“应用目录的父目录”，
    /// 用于捕获卸载器整体删除应用子目录（仅监听应用目录本身可能随目录一起失效）。
    /// 不监听 Windows/用户根目录，避免无关事件过多。
    /// </summary>
    private static void AddProgramParent(HashSet<string> set, string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return;
        try
        {
            var appDirectory = Path.GetDirectoryName(targetPath);
            if (string.IsNullOrWhiteSpace(appDirectory)) return;
            var parent = Path.GetDirectoryName(appDirectory);
            if (string.IsNullOrWhiteSpace(parent)) return;

            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var localPrograms = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");

            bool relevant =
                (!string.IsNullOrWhiteSpace(programFiles) && parent.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(programFilesX86) && parent.StartsWith(programFilesX86, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(localPrograms) && parent.StartsWith(localPrograms, StringComparison.OrdinalIgnoreCase));
            if (relevant && Directory.Exists(parent))
                set.Add(parent);
        }
        catch
        {
            // 忽略无法解析的路径。
        }
    }

    private void OnChanged(object sender, FileSystemEventArgs e) => Schedule();
    private void OnRenamed(object sender, RenamedEventArgs e) => Schedule();
    private void OnError(object sender, ErrorEventArgs e)
    {
        LogService.Warn("文件监听缓冲区异常，安排一次全量校验。");
        Schedule();
    }

    private void Schedule()
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;
        lock (_gate)
        {
            if (_disposed) return;
            _debounce ??= new System.Threading.Timer(OnDebounce, null, Timeout.Infinite, Timeout.Infinite);
            try { _debounce.Change(DebounceMilliseconds, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }
    }

    private void OnDebounce(object? state)
    {
        Interlocked.Exchange(ref _pending, 0);
        if (_disposed) return;
        try
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_disposed) Changed?.Invoke();
            }));
        }
        catch (TaskCanceledException) { }
        catch (InvalidOperationException) { }
    }

    public void Dispose()
    {
        List<FileSystemWatcher> watchers;
        System.Threading.Timer? timer;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            watchers = _watchers.ToList();
            _watchers.Clear();
            timer = _debounce;
            _debounce = null;
        }

        foreach (var watcher in watchers)
            DisposeWatcher(watcher);
        if (timer is not null)
        {
            using var wait = new ManualResetEvent(false);
            if (timer.Dispose(wait)) wait.WaitOne(1000);
        }
    }

    private void DisposeWatcher(FileSystemWatcher watcher)
    {
        try
        {
            watcher.EnableRaisingEvents = false;
            watcher.Created -= OnChanged;
            watcher.Deleted -= OnChanged;
            watcher.Changed -= OnChanged;
            watcher.Renamed -= OnRenamed;
            watcher.Error -= OnError;
            watcher.Dispose();
        }
        catch { }
    }
}
