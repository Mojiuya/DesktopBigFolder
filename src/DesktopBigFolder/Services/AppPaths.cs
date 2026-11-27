// 文件：src\DesktopBigFolder\Services\AppPaths.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.IO;

namespace DesktopBigFolder.Services;

/// <summary>
/// 应用数据路径。D3：全部位于 %LOCALAPPDATA%\DesktopBigFolder，
/// 不写系统目录、不写 Program Files、不写注册表以外的用户级配置。
/// </summary>
internal static class AppPaths
{
    public const string ProductName = "DesktopBigFolder";
    public const string DisplayName = "大文件夹";

    /// <summary>
    /// 默认 %LOCALAPPDATA%\DesktopBigFolder（D3）。
    /// DESKTOPBIGFOLDER_DATA_DIR 仅用于开发/自测隔离，必须为绝对路径；
    /// 生产安装不设置该变量，卸载器清理默认目录。
    /// </summary>
    public static string Root { get; } = ResolveRoot();

    private static string ResolveRoot()
    {
        var overridePath = Environment.GetEnvironmentVariable("DESKTOPBIGFOLDER_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(overridePath) && Path.IsPathFullyQualified(overridePath))
            return Path.GetFullPath(overridePath);
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ProductName);
    }

    public static string ConfigFile => Path.Combine(Root, "config.json");
    public static string LogDirectory => Path.Combine(Root, "logs");
    public static string IconCacheDirectory => Path.Combine(Root, "icon-cache");
    public static string CurrentLogFile => Path.Combine(LogDirectory, "app.log");

    /// <summary>
    /// 保管库根目录（v4）：桌面大文件夹收纳的真实文件存放处。
    /// 放在应用数据目录内，与 config.json 同级，卸载时随数据目录一起清理；
    /// 不放在桌面上，避免在桌面留下可见的容器文件夹。
    /// </summary>
    public static string VaultDirectory => Path.Combine(Root, "Vault");

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(LogDirectory);
        Directory.CreateDirectory(IconCacheDirectory);
    }

    /// <summary>
    /// v1.15.0：把卡片名清洗成合法的文件夹名（桌面上的 InPlace 目录用）。
    /// 只做字符级替换，不改语义；空名回退为“未命名”。
    /// </summary>
    public static string SanitizeFolderName(string? name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new System.Text.StringBuilder();
        foreach (var ch in (name ?? string.Empty).Trim())
            builder.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        var cleaned = builder.ToString().TrimEnd('.', ' ');
        if (cleaned.Length == 0) cleaned = "未命名";
        return cleaned.Length <= 80 ? cleaned : cleaned[..80];
    }
}
