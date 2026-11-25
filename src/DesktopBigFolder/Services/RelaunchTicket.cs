// 文件：src\DesktopBigFolder\Services\RelaunchTicket.cs
// 说明：通过资源管理器以普通权限重启自身时使用的一次性“票券”文件。
//
// 背景（v1.5.0 缺陷修复）：
//   程序检测到以管理员权限运行时要通过 explorer.exe 以普通权限重启自己。
//   原先的实现把标记写成 explorer 的命令行参数：
//       explorer.exe "C:\...\DesktopBigFolder.exe" --relaunched-standard
//   explorer.exe 只认单个路径参数，遇到多出来的开关会解析失败，于是按“打开失败”
//   退回默认位置——用户看到的就是「安装完点完成后没启动程序，反而弹出了文档文件夹」。
//
//   因此改为：explorer.exe 只接收 exe 路径（等价于在资源管理器里双击该 exe），
//   “这次是我主动重定向启动的”改由本地票券文件传递。票券一次性、带有效期，
//   既能防止重启循环，也不会被用户很久以后的手动启动误用。

using System.Globalization;
using System.IO;

namespace DesktopBigFolder.Services;

/// <summary>
/// 一次性重启票券。写入时间戳，读取即作废；超出有效期视为无效。
/// 逻辑与文件路径解耦，便于自测（构造临时目录即可）。
/// </summary>
internal static class RelaunchTicket
{
    /// <summary>票券文件名（位于应用数据目录内）。</summary>
    public const string FileName = "relaunch.ticket";

    /// <summary>有效期：从写入到新进程读取之间的最大允许间隔。</summary>
    public static readonly TimeSpan Validity = TimeSpan.FromSeconds(30);

    /// <summary>允许的时钟回拨容差；避免系统时间被微调后票券直接失效。</summary>
    private static readonly TimeSpan SkewTolerance = TimeSpan.FromSeconds(5);

    /// <summary>取票券文件路径；<paramref name="root"/> 为应用数据目录。</summary>
    public static string PathFor(string root) => Path.Combine(root, FileName);

    /// <summary>
    /// 写入票券，同时记下“发起重定向的进程 Id”。
    /// 新进程据此等待旧进程真正退出，避免两个实例抢单实例互斥体、新进程刚起来就被转发后退出。
    /// 写失败时返回 false（调用方据此放弃重定向启动）。
    /// </summary>
    public static bool Issue(string file, int sourceProcessId)
    {
        try
        {
            var directory = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(file,
                DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture) + "|" +
                sourceProcessId.ToString(CultureInfo.InvariantCulture));
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>撤销票券（重定向启动本身失败时调用，避免残留被下一次手动启动误用）。</summary>
    public static void Revoke(string file)
    {
        try
        {
            if (File.Exists(file)) File.Delete(file);
        }
        catch
        {
            // 删不掉也不影响主流程：票券会因超期而自然失效。
        }
    }

    /// <summary>
    /// 读取并立即删除票券；只有“存在、可解析且未超期”才返回 true。
    /// 无论结果如何，文件都会被清掉，保证一张票只生效一次。
    /// </summary>
    /// <param name="sourceProcessId">发起重定向的旧进程 Id；无法解析时为 0。</param>
    public static bool Consume(string file, DateTime nowUtc, out int sourceProcessId)
    {
        sourceProcessId = 0;
        try
        {
            if (!File.Exists(file)) return false;

            var text = File.ReadAllText(file).Trim();
            var parts = text.Split('|');
            if (parts.Length > 1 &&
                int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) &&
                pid > 0)
            {
                sourceProcessId = pid;
            }

            DateTime writtenUtc;
            if (!long.TryParse(parts[0], NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var ticks) || ticks <= 0)
            {
                // 内容异常时退回文件修改时间，仍受同一有效期约束。
                writtenUtc = File.GetLastWriteTimeUtc(file);
            }
            else
            {
                writtenUtc = new DateTime(ticks, DateTimeKind.Utc);
            }

            Revoke(file);

            var age = nowUtc - writtenUtc;
            return age >= -SkewTolerance && age <= Validity;
        }
        catch
        {
            return false;
        }
    }
}
