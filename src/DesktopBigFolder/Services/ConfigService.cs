// 文件：src\DesktopBigFolder\Services\ConfigService.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopBigFolder.Models;

namespace DesktopBigFolder.Services;

/// <summary>
/// 配置持久化（D3）。只处理 JSON 与原子替换，不包含任何 UI 逻辑。
/// 写入采用“临时文件 + 覆盖移动”，避免断电/崩溃留下半截 JSON。
/// </summary>
internal sealed class ConfigService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // 顺序重要：CardTheme 有专用转换器（要兼容旧名 "White"/"Black"），
        // 必须排在通用枚举转换器之前，否则会先被通用转换器接管、旧配置直接读不动。
        Converters = { new CardThemeJsonConverter(), new JsonStringEnumConverter() }
    };

    /// <summary>
    /// 仅供自测使用：与生产读写完全一致的序列化选项。
    /// 用它（而不是自测里另建一份）才能真正覆盖“转换器顺序”“枚举写法”这些细节。
    /// </summary>
    internal static JsonSerializerOptions TestOptions => Options;

    private readonly object _gate = new();

    /// <summary>
    /// 加载配置。损坏文件会改名为 .corrupt-时间戳 保留现场，然后返回默认配置。
    /// 不静默丢弃用户数据：原文件始终保留在本地。
    /// </summary>
    public AppConfig Load()
    {
        lock (_gate)
        {
            AppPaths.EnsureDirectories();
            if (!File.Exists(AppPaths.ConfigFile))
                return new AppConfig();

            try
            {
                var json = File.ReadAllText(AppPaths.ConfigFile);
                var config = JsonSerializer.Deserialize<AppConfig>(json, Options) ?? new AppConfig();
                Normalize(config);
                return config;
            }
            catch (Exception ex)
            {
                LogService.Error("配置读取失败，已保留损坏文件并回退默认配置。", ex);
                TryBackupCorruptFile();
                return new AppConfig();
            }
        }
    }

    /// <summary>原子保存配置。失败只记日志，不抛出到 UI。</summary>
    public bool Save(AppConfig config)
    {
        lock (_gate)
        {
            try
            {
                Normalize(config);
                AppPaths.EnsureDirectories();
                var json = JsonSerializer.Serialize(config, Options);
                var temp = AppPaths.ConfigFile + ".tmp";
                File.WriteAllText(temp, json, new System.Text.UTF8Encoding(false));
                File.Move(temp, AppPaths.ConfigFile, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                LogService.Error("配置保存失败。", ex);
                return false;
            }
        }
    }

    /// <summary>修正反序列化后可能出现的越界值，并去掉重复 Id。</summary>
    public static void Normalize(AppConfig config)
    {
        // v1 -> v2 -> ... -> v7：旧配置缺少新字段时使用默认值；字号上限统一为 30pt。
        // v4 新增“保管方式”，旧条目一律按纯引用处理（文件从未被移动过）。
        // v6：背景改为整屏一次模糊（消除桌面/任务栏的拼接分界线），任务栏默认保持清晰；
        //     旧配置里“模糊任务栏=开”是 v1.8.0 的默认值而非用户明确选择，这里一次性改回清晰。
        // v7：移除“卡片皮肤”（字段直接消失，反序列化时被忽略，不需要迁移代码）；
        //     主题扩为四种（0/1 仍是浅色/深色，与旧 White/Black 对齐）；
        //     新增卡片背景模糊与图标遮罩。
        // v8：背景改读桌面壁纸层像素，新增“跟随动态壁纸”开关（默认关，静态壁纸无需开启）。
        // v9：移除“大文件夹背景”高斯模糊与实时刷新；旧配置里的对应字段不再有对应属性，直接忽略。
        // v10：新增 StorageMode，条目从保管库迁到桌面同名真实文件夹（InPlace）。
        //      旧配置 incoming=9 时不做数据迁移，各条目的路径字段已足以表达位置。
        // v11：移除 BlurTaskbar（旧配置里的该字段反序列化时被忽略），新增 DisableAnimations。
        // v12：表面形式与配色主题拆开（CardStyle），新增 CardOpacity / LiveBlurFps。
        // v13：新增壁纸放置校准缓存（WallpaperOffsetX/Y + Stamp）。
        config.SchemaVersion = 13;
        if (!Enum.IsDefined(config.StorageMode)) config.StorageMode = StorageModel.Vault;
        config.Folders ??= new List<BigFolderModel>();
        config.NameFontSize = NameStyle.Clamp(config.NameFontSize);
        if (string.IsNullOrWhiteSpace(config.NameFontFamily))
            config.NameFontFamily = "Segoe UI Variable Text";
        if (!Enum.IsDefined(config.CardTheme)) config.CardTheme = CardTheme.Light;
        if (!Enum.IsDefined(config.IconMask)) config.IconMask = IconMask.None;
        // v1.18.0：旧配置（schema ≤ 11）里没有 CardStyle 字段，反序列化时该属性保持
        // 初始化器给的 StaticBlur——这正好等于旧版本“玻璃 + 壁纸模糊”的实际观感，
        // 升级后不会突然变成纯色。这里只防御“手改过的越界数字”。
        if (!Enum.IsDefined(config.CardStyle)) config.CardStyle = CardStyle.StaticBlur;
        config.CardOpacity = AppearanceLimits.ClampCardOpacity(config.CardOpacity);
        config.LiveBlurFps = AppearanceLimits.ClampLiveBlurFps(config.LiveBlurFps);
        // v1.19.0：壁纸放置偏移。手改配置时可能写入离谱数值，这里钳到 ±4096 DIP；
        // 真正是否可用由 WallpaperPlacement.Restore 按“屏幕短边 25%”再判一次。
        config.WallpaperOffsetX = double.IsFinite(config.WallpaperOffsetX)
            ? Math.Clamp(config.WallpaperOffsetX, -4096, 4096) : 0;
        config.WallpaperOffsetY = double.IsFinite(config.WallpaperOffsetY)
            ? Math.Clamp(config.WallpaperOffsetY, -4096, 4096) : 0;
        config.WallpaperOffsetStamp ??= string.Empty;
        // 托盘滑块允许 0–100，配置层统一存 0.0–1.0；NaN/Infinity 回落到“无背景”。
        config.NameBackgroundOpacity = double.IsFinite(config.NameBackgroundOpacity)
            ? Math.Clamp(config.NameBackgroundOpacity, 0.0, 1.0)
            : 0.0;
        // v1.8.0：展开背景模糊半径 0–30（越界钳制、NaN 回落默认），圆角缩放 0–1。
        config.PanelBlurRadius = AppearanceLimits.ClampBlurRadius(config.PanelBlurRadius);
        config.CornerRadiusScale = AppearanceLimits.ClampCornerScale(config.CornerRadiusScale);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in config.Folders)
        {
            folder.Normalize();
            if (!seen.Add(folder.Id))
                folder.Id = Guid.NewGuid().ToString("N");
            if (folder.Items is null)
                folder.Items = new System.Collections.ObjectModel.ObservableCollection<IconReference>();
            foreach (var item in folder.Items)
            {
                if (string.IsNullOrWhiteSpace(item.Id))
                    item.Id = Guid.NewGuid().ToString("N");
                item.SourcePath ??= string.Empty;
                item.DisplayName ??= string.Empty;

                // v4 迁移：枚举越界值回落到纯引用。
                if (!Enum.IsDefined(item.Storage))
                    item.Storage = ItemStorage.Reference;

                if (item.Storage == ItemStorage.Vault)
                {
                    // 丢了相对路径就无法定位保管库文件，只能退回纯引用，
                    // 否则启动核对会误判成“两边都找不到”而删除条目。
                    if (string.IsNullOrWhiteSpace(item.VaultRelativePath))
                    {
                        item.Storage = ItemStorage.Reference;
                    }
                    else if (string.IsNullOrWhiteSpace(item.OriginalPath))
                    {
                        item.OriginalPath = item.SourcePath;
                    }
                }
            }
        }
    }

    private static void TryBackupCorruptFile()
    {
        try
        {
            var target = AppPaths.ConfigFile + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            File.Move(AppPaths.ConfigFile, target, overwrite: true);
        }
        catch
        {
            // 备份失败也应继续启动；原文件仍在原处。
        }
    }
}
