// 文件：src\DesktopBigFolder\Services\LogService.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.IO;
using System.Text;

namespace DesktopBigFolder.Services;

/// <summary>
/// 轻量本地日志：仅写入 %LOCALAPPDATA%\DesktopBigFolder\logs，不上传、不联网。
/// 单文件超过 1 MiB 轮转，最多保留 3 个文件，避免无限增长。
/// </summary>
internal static class LogService
{
    private static readonly object Gate = new();
    private const long MaxBytes = 1024 * 1024;
    private const int MaxFiles = 3;

    /// <summary>
    /// 目录只需确认一次（v1.5.0）：原来每条日志都调用 EnsureDirectories，
    /// 那是 3 次 Directory.CreateDirectory 系统调用；日志是热路径，没必要重复。
    /// </summary>
    private static volatile bool _directoriesReady;

    public static void Info(string message) => Write("INFO", message, null);
    public static void Warn(string message) => Write("WARN", message, null);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            if (!_directoriesReady)
            {
                AppPaths.EnsureDirectories();
                _directoriesReady = true;
            }
            lock (Gate)
            {
                RotateIfNeeded();
                var line = new StringBuilder()
                    .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"))
                    .Append(" [").Append(level).Append("] ")
                    .Append(message);
                if (ex is not null)
                    line.AppendLine().Append(ex);
                File.AppendAllText(AppPaths.CurrentLogFile, line.AppendLine().ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // 日志失败不能影响主流程；无控制台、无弹窗。
        }
    }

    private static void RotateIfNeeded()
    {
        var file = new FileInfo(AppPaths.CurrentLogFile);
        if (!file.Exists || file.Length < MaxBytes) return;
        for (int i = MaxFiles - 1; i >= 1; i--)
        {
            var source = Path.Combine(AppPaths.LogDirectory, $"app.{i}.log");
            var target = Path.Combine(AppPaths.LogDirectory, $"app.{i + 1}.log");
            if (File.Exists(source))
            {
                if (File.Exists(target)) File.Delete(target);
                File.Move(source, target);
            }
        }
        var first = Path.Combine(AppPaths.LogDirectory, "app.1.log");
        if (File.Exists(first)) File.Delete(first);
        File.Move(AppPaths.CurrentLogFile, first);
    }
}
