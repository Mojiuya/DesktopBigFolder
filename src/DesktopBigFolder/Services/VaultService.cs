// 文件：src\DesktopBigFolder\Services\VaultService.cs
// 说明：保管库（Vault）。把桌面收进来的条目“真实移入”应用数据目录，
// 桌面图标因此必然消失——不再依赖资源管理器“显示隐藏文件”的设置，也不再改写 Hidden 属性。
// 拖出、移除、删除视图、退出程序时按记录移回原桌面路径；启动时先核对再收纳。

using System.IO;
using DesktopBigFolder.Models;
using DesktopBigFolder.Native;

namespace DesktopBigFolder.Services;

/// <summary>
/// 保管库收纳服务（v4 收纳模型）。
///
/// 目录结构（全部位于 %LOCALAPPDATA%\DesktopBigFolder\Vault）：
///   Vault\&lt;folderId&gt;\原始文件名
/// 同一目录重名时依次使用 “名称 (2).ext”“名称 (3).ext”。
///
/// 安全边界：
///  - 只移动“桌面根目录下的直接子项”，其他目录的文件保持纯引用，绝不动它；
///  - 只用 File.Move/Directory.Move（同卷为原子重命名，不产生中间副本），跨卷直接拒绝并退化为引用；
///  - 还原时目标已存在同名文件则自动改名，绝不覆盖用户后建的文件；
///  - 任何删除动作只发生在“移空后的自身目录”，不做递归删除用户数据。
/// </summary>
internal sealed class VaultService
{
    /// <summary>保管库根目录；自测可传入临时目录以隔离真实数据。</summary>
    public string Root { get; }

    /// <summary>
    /// 收纳时是否要求源条目位于桌面根目录。
    /// 生产环境必须为 true；仅自测传 false，因为自测不能碰用户真实桌面。
    /// </summary>
    private readonly bool _requireDesktop;

    /// <summary>
    /// 移动串行闸门。
    /// 背景（缺陷修复）：连续快速从大文件夹拖出图标时，多个还原操作会并发地
    /// 在同一桌面目录里生成目标名并立即移动，产生"同名目标"与"目录被占用"两类竞争，
    /// 最终以 UnauthorizedAccessException 的形式暴露给用户。
    /// 这里把所有收纳/还原动作串成单线程，代价是拖出几乎无感知（同卷重命名是微秒级）。
    /// </summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>单次移动的最大尝试次数；用于吸收杀软扫描/云同步短暂占用句柄造成的失败。</summary>
    private const int MaxMoveAttempts = 4;

    public VaultService(string? root = null, bool requireDesktop = true)
    {
        Root = Path.GetFullPath(string.IsNullOrWhiteSpace(root) ? AppPaths.VaultDirectory : root!);
        _requireDesktop = requireDesktop;
    }

    /// <summary>用户桌面绝对路径（还原目标缺省值）。</summary>
    public static string DesktopDirectory =>
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    /// <summary>
    /// 把一个刚加入大文件夹的条目收纳进保管库。
    /// 返回 false 时 <paramref name="error"/> 给出可读原因，调用方应退化为“引用 + 隐藏属性”。
    /// </summary>
    public bool TryStore(BigFolderModel folder, IconReference item, out string error)
    {
        // 与还原共用同一闸门：避免“收纳”和“还原”在同一目录并发时互相踩踏。
        _gate.Wait();
        try { return TryStoreCore(folder, item, out error); }
        finally { _gate.Release(); }
    }

    /// <summary>收纳实现；调用方必须已持有 <see cref="_gate"/>。</summary>
    private bool TryStoreCore(BigFolderModel folder, IconReference item, out string error)
    {
        error = string.Empty;
        try
        {
            var source = item.SourcePath;
            if (string.IsNullOrWhiteSpace(source) || (!File.Exists(source) && !Directory.Exists(source)))
            {
                error = "源文件不存在";
                return false;
            }

            // 只有桌面根目录的条目才收纳；从资源管理器其他目录拖进来的文件保持原样（只登记路径）。
            if (_requireDesktop && !DesktopIconService.IsOnDesktop(source))
            {
                error = "不在桌面根目录，保持纯引用";
                return false;
            }

            // 跨卷移动会退化成“复制 + 删除”，大文件夹会明显卡顿且有中断风险，直接拒绝。
            if (!IsSameVolume(source, Root))
            {
                error = "原文件与保管库不在同一磁盘卷";
                return false;
            }

            var isDirectory = Directory.Exists(source);
            var name = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(name))
            {
                error = "无法解析文件名";
                return false;
            }

            var folderDirectory = Path.Combine(Root, folder.Id);
            Directory.CreateDirectory(folderDirectory);
            var destination = BuildUniquePath(folderDirectory, name, isDirectory);
            if (!TryMovePath(source, destination, out error))
                return false;

            // 首次收纳才记录原始路径；之后（退出还原 → 启动再收纳）沿用旧记录，避免路径漂移。
            if (string.IsNullOrWhiteSpace(item.OriginalPath))
                item.OriginalPath = source;
            item.VaultRelativePath = Path.GetRelativePath(Root, destination);
            item.Storage = ItemStorage.Vault;
            item.SourcePath = destination;
            item.InVault = true;
            // 移动模型下不再需要隐藏属性；顺手清掉旧版本留下的标记。
            item.HiddenByApp = false;

            NativeMethods.NotifyDirectoryChanged(Path.GetDirectoryName(source));
            LogService.Info($"已收纳到保管库：{name} → {item.VaultRelativePath}");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name;
            LogService.Warn($"收纳到保管库失败：{item.SourcePath}；{error}");
            return false;
        }
    }

    /// <summary>
    /// 把保管库条目移回原桌面路径。
    /// <paramref name="keepStorage"/> = true 用于“程序退出”：文件回桌面，但仍记为保管库条目，
    /// 下次启动会重新收纳；拖出/移除/删除视图时必须用 false，彻底转为普通引用。
    /// </summary>
    public bool TryRestore(IconReference item, bool keepStorage, out string error)
    {
        // 连续快速拖出会让多个还原请求几乎同时到达；串行化后再动手，
        // 从根上消除“同一目标名被两个线程同时创建”的竞争。
        _gate.Wait();
        try { return TryRestoreCore(item, keepStorage, out error); }
        finally { _gate.Release(); }
    }

    /// <summary>还原实现；调用方必须已持有 <see cref="_gate"/>。</summary>
    private bool TryRestoreCore(IconReference item, bool keepStorage, out string error)
    {
        error = string.Empty;
        if (item is null || item.Storage != ItemStorage.Vault) return true;

        var stored = ResolveVaultPath(item);
        if (stored is null || (!File.Exists(stored) && !Directory.Exists(stored)))
        {
            // 保管库内已没有该文件：可能上次已还原成功，按状态修正即可，不算失败。
            item.InVault = false;
            if (!keepStorage) item.Storage = ItemStorage.Reference;
            return true;
        }

        var original = item.OriginalPath;
        if (string.IsNullOrWhiteSpace(original))
        {
            error = "缺少原始桌面路径";
            item.InVault = false;
            if (!keepStorage) item.Storage = ItemStorage.Reference;
            return false;
        }

        try
        {
            // 目标目录可能已被删除（用户整理过桌面）→ 退回桌面根目录，保证文件一定回到可见位置。
            var targetDirectory = Path.GetDirectoryName(original);
            if (string.IsNullOrWhiteSpace(targetDirectory) || !Directory.Exists(targetDirectory))
                targetDirectory = DesktopDirectory;

            var isDirectory = Directory.Exists(stored);
            var name = Path.GetFileName(original.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!TryMoveWithRetry(stored, targetDirectory, name, isDirectory, out var destination, out error))
                return false;

            item.SourcePath = destination;
            // 记录“当前实际桌面路径”，这样退出后重新收纳时仍然对得上。
            item.OriginalPath = destination;
            item.InVault = false;
            if (!keepStorage) item.Storage = ItemStorage.Reference;

            NativeMethods.NotifyDirectoryChanged(targetDirectory);
            LogService.Info($"已从保管库还原：{Path.GetFileName(destination)}");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name;
            LogService.Warn($"从保管库还原失败：{item.SourcePath}；{error}");
            return false;
        }
    }

    /// <summary>
    /// 还原一个大文件夹的全部条目（删除视图、取件前使用）。
    /// <paramref name="skipInPlace"/> = true 用于**程序退出**：
    /// InPlace 条目本来就住在桌面上的文件夹里，退出时不该搬动（v1.15.0）。
    /// </summary>
    public int RestoreFolder(BigFolderModel folder, bool keepStorage = false, bool skipInPlace = false)
    {
        int restored = 0;
        foreach (var item in folder.Items.ToArray())
        {
            if (skipInPlace && IsInPlace(item)) continue;
            if (TryRestore(item, keepStorage, out _)) restored++;
        }
        return restored;
    }

    /// <summary>
    /// v1.15.0：条目是否住在保管库之外（即桌面真实文件夹里）。
    ///
    /// 判定只看解析出的绝对路径是否落在 <see cref="Root"/> 之下，
    /// 因此不需要额外的 schema 字段：绝对路径就是 InPlace 的标记。
    /// </summary>
    public bool IsInPlace(IconReference item)
    {
        var path = ResolveVaultPath(item);
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return !full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// v1.15.0：把桌面上的项直接搬进卡片的 InPlace 目录（桌面上的真实文件夹）。
    /// 同卷 rename，不复制；跨卷直接拒绝，绝不偷偷拷贝。
    /// </summary>
    public bool TryStoreInPlace(BigFolderModel folder, IconReference item, out string error)
    {
        error = string.Empty;
        var directory = folder.BackendDirectory;
        if (string.IsNullOrWhiteSpace(directory))
        {
            error = "卡片未配置 InPlace 目录";
            return false;
        }

        _gate.Wait();
        try
        {
            var source = item.SourcePath;
            if (!File.Exists(source) && !Directory.Exists(source))
            {
                error = "源文件不存在";
                return false;
            }
            if (!IsSameVolume(directory, source))
            {
                error = "跨卷，拒绝复制";
                return false;
            }

            Directory.CreateDirectory(directory);
            ApplyBackendAttributes(directory);
            bool isDirectory = Directory.Exists(source);
            var name = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var destination = BuildUniquePath(directory, name, isDirectory);
            if (!TryMovePath(source, destination, out error))
                return false;

            if (string.IsNullOrWhiteSpace(item.OriginalPath)) item.OriginalPath = source;
            // 绝对路径即 InPlace 标记；旧版本读到时仍按保管库条目还原，不会丢文件。
            item.VaultRelativePath = destination;
            item.SourcePath = destination;
            item.Storage = ItemStorage.Vault;
            item.InVault = true;
            item.HiddenByApp = false;
            NativeMethods.NotifyDirectoryChanged(Path.GetDirectoryName(source));
            LogService.Info($"已搬入桌面文件夹：{name} → {destination}");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name;
            LogService.Warn($"搬入桌面文件夹失败：{item.SourcePath}；{error}");
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// v1.15.0：把一张卡片的全部条目迁进它的 InPlace 目录，并记录 journal
    /// （每行「源\t目标」），用于失败时逐条回滚。
    /// </summary>
    public int MigrateFolderInPlace(BigFolderModel folder, string targetDirectory,
        List<string>? journal, out string error)
    {
        error = string.Empty;
        int moved = 0;
        _gate.Wait();
        try
        {
            Directory.CreateDirectory(targetDirectory);
            ApplyBackendAttributes(targetDirectory);
            foreach (var item in folder.Items.ToArray())
            {
                var stored = ResolveVaultPath(item);
                if (stored is null || (!File.Exists(stored) && !Directory.Exists(stored)))
                {
                    // 正常退出会把保管库文件还原到桌面：迁移要能接住这种状态。
                    var original = item.OriginalPath;
                    if (!string.IsNullOrWhiteSpace(original) &&
                        (File.Exists(original) || Directory.Exists(original)))
                    {
                        stored = original;
                    }
                    else
                    {
                        LogService.Warn($"迁移跳过（文件不存在）：{item.DisplayName}");
                        continue;
                    }
                }
                if (!IsSameVolume(stored, targetDirectory))
                {
                    LogService.Warn($"迁移跳过（跨卷）：{item.DisplayName}");
                    continue;
                }

                bool isDirectory = Directory.Exists(stored);
                var name = Path.GetFileName(stored.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                var destination = BuildUniquePath(targetDirectory, name, isDirectory);
                if (!TryMovePath(stored, destination, out var moveError))
                {
                    LogService.Warn($"迁移失败：{name}；{moveError}");
                    error = moveError;
                    continue;
                }

                journal?.Add($"{stored}\t{destination}");
                item.VaultRelativePath = destination;
                item.SourcePath = destination;
                item.Storage = ItemStorage.Vault;
                item.InVault = true;
                item.HiddenByApp = false;
                moved++;
            }

            folder.BackendDirectory = targetDirectory;
            return moved;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name;
            return moved;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// v1.14.1：把一个保管库条目在**大文件夹之间**移动。
    ///
    /// 保管库按 <c>folder.Id</c> 分目录存放，换文件夹必须把文件一起搬过去；
    /// 只改条目归属会让 VaultRelativePath 继续指向旧目录，下次启动被当成失效条目，
    /// 文件就“消失”在旧 folderId 目录里了。
    /// </summary>
    public bool TryRelocate(IconReference item, BigFolderModel target, out string error)
    {
        error = string.Empty;
        if (item is null || item.Storage != ItemStorage.Vault) return true;

        _gate.Wait();
        try
        {
            var stored = ResolveVaultPath(item);
            if (stored is null || (!File.Exists(stored) && !Directory.Exists(stored)))
            {
                // 保管库里已经没有文件：按纯引用处理，别留下“假保管库”状态。
                item.VaultRelativePath = string.Empty;
                item.Storage = ItemStorage.Reference;
                item.InVault = false;
                return true;
            }

            var directory = string.IsNullOrWhiteSpace(target.BackendDirectory)
                ? Path.Combine(Root, target.Id)
                : target.BackendDirectory;
            Directory.CreateDirectory(directory);
            // 目标是 InPlace 卡片时，新建出来的目录要立刻隐身（跨卡片拖到一张空卡片会走到这里）。
            if (!string.IsNullOrWhiteSpace(target.BackendDirectory))
                ApplyBackendAttributes(directory);
            bool isDirectory = Directory.Exists(stored);
            var name = Path.GetFileName(stored.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var destination = BuildUniquePath(directory, name, isDirectory);
            if (!TryMovePath(stored, destination, out error))
                return false;

            // v1.15.0：目标是 InPlace 目录时必须写**绝对路径**（绝对路径即 InPlace 标记）；
            // 写相对路径会得到 “..\..\Desktop\墙\x.lnk”，ResolveVaultPath 的越界保护会判成无效。
            item.VaultRelativePath = string.IsNullOrWhiteSpace(target.BackendDirectory)
                ? Path.GetRelativePath(Root, destination)
                : destination;
            item.SourcePath = destination;
            item.InVault = true;
            LogService.Info($"保管库条目已换文件夹：{name} → {item.VaultRelativePath}");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name;
            LogService.Warn($"保管库条目换文件夹失败：{item.DisplayName}；{error}");
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>还原全部条目；程序退出时用 keepStorage=true 保留“应收纳”状态。</summary>
    public int RestoreAll(IEnumerable<BigFolderModel> folders, bool keepStorage, bool skipInPlace = false)
    {
        int restored = 0;
        foreach (var folder in folders)
            restored += RestoreFolder(folder, keepStorage, skipInPlace);
        return restored;
    }

    /// <summary>
    /// 启动核对（用户选择“下次启动自动核对并还原缺失项”）：
    ///  1) 保管库里有文件 → 保持收纳，并修正 SourcePath；
    ///  2) 保管库没有、桌面有 → 上次退出时已还原，重新收纳；
    ///  3) 两边都没有 → 视为失效引用，移除；
    ///  4) 两边都有同名文件 → 保留保管库副本，绝不覆盖桌面上的新文件，只记日志。
    /// 另外把“配置里已不存在的 folderId 目录”里的文件尽量移回桌面，避免文件被孤立在保管库。
    /// </summary>
    public int Reconcile(List<BigFolderModel> folders)
    {
        int changed = 0;
        var knownFolderIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var folder in folders)
        {
            knownFolderIds.Add(folder.Id);
            bool folderChanged = false;
            for (int i = folder.Items.Count - 1; i >= 0; i--)
            {
                var item = folder.Items[i];
                if (item.Storage != ItemStorage.Vault)
                {
                    // v1.15.4：InPlace 卡片里残留的「桌面引用」自愈。
                    //
                    // 典型来源：文件被更高完整性级别或安全软件保护，迁移时普通权限搬不动
                    // （能读能复制，但 rename 返回 ERROR_ACCESS_DENIED），只能降级为引用、
                    // 文件留在桌面根目录。用户以管理员身份启动一次，这里就会把它真正搬进
                    // 卡片的桌面文件夹，转成正常的 InPlace 条目；普通权限下这次尝试只会
                    // 静默失败一次，不改变任何状态。
                    if (item.Storage == ItemStorage.Reference &&
                        _requireDesktop &&
                        !string.IsNullOrWhiteSpace(folder.BackendDirectory) &&
                        DesktopIconService.IsOnDesktop(item.SourcePath))
                    {
                        if (TryStoreInPlace(folder, item, out _))
                        {
                            folderChanged = true;
                            LogService.Info($"桌面残留条目已归位：{item.DisplayName} → {folder.BackendDirectory}");
                        }
                    }

                    // 升级迁移：旧版本用“隐藏属性”收纳的桌面项（HiddenByApp=true）改为保管库收纳。
                    // 这样升级后用户已有的收纳条目也会真正从桌面消失，而不是只变淡。
                    if (item.Storage == ItemStorage.Reference && item.HiddenByApp && _requireDesktop)
                    {
                        if (TryStore(folder, item, out var migrateError))
                        {
                            folderChanged = true;
                        }
                        else
                        {
                            LogService.Warn($"旧收纳条目迁移到保管库失败，继续用隐藏属性：{item.SourcePath}；{migrateError}");
                        }
                    }
                    continue;
                }

                var stored = ResolveVaultPath(item);
                bool hasStored = stored is not null && (File.Exists(stored) || Directory.Exists(stored));
                var original = item.OriginalPath;
                bool hasOriginal = !string.IsNullOrWhiteSpace(original) &&
                                    (File.Exists(original) || Directory.Exists(original));

                if (hasStored)
                {
                    if (hasOriginal)
                    {
                        LogService.Warn(
                            $"收纳冲突：桌面与保管库同时存在“{Path.GetFileName(original!)}”，保留保管库副本，桌面文件原样不动。");
                    }
                    if (!string.Equals(item.SourcePath, stored, StringComparison.OrdinalIgnoreCase))
                    {
                        item.SourcePath = stored!;
                        folderChanged = true;
                    }
                    item.InVault = true;
                    continue;
                }

                if (hasOriginal)
                {
                    // 上次退出时已移回桌面（正常重启路径），这里重新收纳。
                    item.SourcePath = original!;
                    item.InVault = false;
                    // v1.15.0：InPlace 卡片重新收回到它自己的桌面文件夹，而不是保管库。
                    string storeError;
                    bool ok = string.IsNullOrWhiteSpace(folder.BackendDirectory)
                        ? TryStore(folder, item, out storeError)
                        : TryStoreInPlace(folder, item, out storeError);
                    if (!ok)
                    {
                        item.Storage = ItemStorage.Reference;
                        LogService.Warn($"重新收纳失败，退化为引用并保持可见：{item.SourcePath}；{storeError}");
                    }
                    folderChanged = true;
                    continue;
                }

                folder.Items.RemoveAt(i);
                folderChanged = true;
                changed++;
                LogService.Warn($"条目在保管库与桌面均不存在，已移除：{item.DisplayName}");
            }

            if (folderChanged)
            {
                folder.NotifyItemsChanged();
                changed++;
            }
        }

        ReclaimOrphanDirectories(knownFolderIds);
        return changed;
    }

    /// <summary>
    /// 把保管库内“配置里已经没有对应大文件夹”的目录里的文件移回桌面。
    /// 只做移出与删除空目录，不递归删除任何仍有内容的目录。
    /// </summary>
    private void ReclaimOrphanDirectories(HashSet<string> knownFolderIds)
    {
        try
        {
            if (!Directory.Exists(Root)) return;
            foreach (var directory in Directory.GetDirectories(Root))
            {
                var id = Path.GetFileName(directory);
                if (string.IsNullOrEmpty(id) || knownFolderIds.Contains(id)) continue;

                var desktop = DesktopDirectory;
                int moved = 0;
                foreach (var entry in Directory.GetFileSystemEntries(directory))
                {
                    var name = Path.GetFileName(entry);
                    var isDirectory = Directory.Exists(entry);
                    var destination = BuildUniquePath(desktop, name, isDirectory);
                    if (TryMovePath(entry, destination, out _))
                        moved++;
                }

                try
                {
                    // 只有目录已空才删除；非空目录保留，避免误删。
                    if (Directory.GetFileSystemEntries(directory).Length == 0)
                        Directory.Delete(directory);
                }
                catch { }

                if (moved > 0)
                    LogService.Warn($"保管库中残留的视图目录（{id}）已把 {moved} 个文件移回桌面。");
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"清理保管库残留目录失败：{ex.GetType().Name}");
        }
    }

    /// <summary>把条目记录的相对路径解析为绝对路径，并防止目录穿越到保管库之外。</summary>
    public string? ResolveVaultPath(IconReference item)
    {
        var relative = item.VaultRelativePath;
        if (string.IsNullOrWhiteSpace(relative)) return null;
        try
        {
            if (Path.IsPathRooted(relative)) return relative;
            var full = Path.GetFullPath(Path.Combine(Root, relative));
            var guard = Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return full.StartsWith(guard, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 在 <paramref name="directory"/> 下生成不冲突的目标路径。
    /// 目录本身就是移动目标，不做重命名；已存在时依次追加 “ (2)”“ (3)”…，绝不覆盖。
    /// </summary>
    public static string BuildUniquePath(string directory, string name, bool isDirectory)
    {
        var candidate = Path.Combine(directory, name);
        if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;

        string stem;
        string extension;
        if (isDirectory)
        {
            // 文件夹不加后缀，直接追加编号，例如 “项目 (2)”。
            stem = name;
            extension = string.Empty;
        }
        else
        {
            extension = Path.GetExtension(name);
            stem = name[..^extension.Length];
        }

        for (int index = 2; index < 1000; index++)
        {
            candidate = Path.Combine(directory, $"{stem} ({index}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        return Path.Combine(directory, $"{stem} ({Guid.NewGuid():N}){extension}");
    }

    /// <summary>判断两个路径是否在同一磁盘卷（跨卷移动会退化为复制，必须拒绝）。</summary>
    public static bool IsSameVolume(string pathA, string pathB)
    {
        try
        {
            var rootA = Path.GetPathRoot(Path.GetFullPath(pathA));
            var rootB = Path.GetPathRoot(Path.GetFullPath(pathB));
            if (string.IsNullOrEmpty(rootA) || string.IsNullOrEmpty(rootB)) return false;
            return string.Equals(rootA, rootB, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 带重试与目标目录回退的还原移动。
    ///
    /// 修复的两类真实故障（对应“连续快速拖出时报 UnauthorizedAccessException”）：
    ///  1) 目标目录是 <c>C:\Users\Public\Desktop</c>（公共桌面）。普通权限不可写，
    ///     移动会抛 UnauthorizedAccessException——这类条目单个拖出就会失败；
    ///  2) 杀毒/云同步刚扫过源文件，句柄尚未释放，移动瞬时失败。
    /// 因此：权限类错误改投用户桌面根目录；其它错误指数退避重试；
    /// 每轮都重新计算不冲突目标名，避免与并发请求撞名。
    /// </summary>
    private bool TryMoveWithRetry(string source, string preferredDirectory, string name, bool isDirectory,
        out string destination, out string error)
    {
        destination = string.Empty;
        error = string.Empty;
        var directory = preferredDirectory;
        Exception? failure = null;

        for (int attempt = 1; attempt <= MaxMoveAttempts; attempt++)
        {
            destination = BuildUniquePath(directory, name, isDirectory);
            if (TryMovePathDiagnostic(source, destination, out failure))
                return true;

            // 源已不在：多半是另一次请求或另一个实例完成了移动，交给调用方重新核对状态。
            if (!File.Exists(source) && !Directory.Exists(source))
            {
                error = "源路径不存在";
                return false;
            }

            // 权限类错误：换到用户桌面根目录（一定属于当前用户、可写）。
            if (IsPermissionError(failure) && !IsSameDirectory(directory, DesktopDirectory))
            {
                LogService.Warn($"还原到“{directory}”被拒绝（{failure!.GetType().Name}），改投用户桌面。");
                directory = DesktopDirectory;
                continue;
            }

            if (attempt < MaxMoveAttempts)
            {
                // 80/160/240ms 退避：足够让扫描器释放句柄，又不会让用户感到卡顿。
                Thread.Sleep(80 * attempt);
            }
        }

        error = failure switch
        {
            UnauthorizedAccessException => $"目标目录不可写：{directory}",
            IOException => "文件正被其他程序占用，或目标位置出现同名项",
            _ => failure?.GetType().Name ?? "移动失败"
        };
        LogService.Warn($"还原移动失败：{source} → {directory}；{error}；HResult=0x{failure?.HResult:X8}");
        return false;
    }

    /// <summary>判断异常是否属于“没有目录写权限”（0x80070005 ERROR_ACCESS_DENIED）。</summary>
    private static bool IsPermissionError(Exception? exception)
        => exception is UnauthorizedAccessException ||
           (exception is IOException && (exception.HResult & 0xFFFF) == 5);

    /// <summary>比较两个目录是否为同一路径（忽略大小写与末尾分隔符差异）。</summary>
    private static bool IsSameDirectory(string first, string second)
    {
        try
        {
            var a = Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var b = Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>移动并保留原始异常，供上层区分“权限不足”和“被占用”。</summary>
    private static bool TryMovePathDiagnostic(string source, string destination, out Exception? exception)
    {
        exception = null;
        try
        {
            if (Directory.Exists(source))
                Directory.Move(source, destination);
            else if (File.Exists(source))
                File.Move(source, destination);
            else
            {
                exception = new FileNotFoundException("源路径不存在", source);
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            exception = ex;
            return false;
        }
    }

    /// <summary>移动文件或目录；同卷内 File.Move / Directory.Move 为原子重命名。</summary>
    public static bool TryMovePath(string source, string destination, out string error)    {
        error = string.Empty;
        try
        {
            if (Directory.Exists(source))
                Directory.Move(source, destination);
            else if (File.Exists(source))
                File.Move(source, destination);
            else
            {
                error = "源路径不存在";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name;
            return false;
        }
    }

    /// <summary>
    /// v1.15.1：InPlace 后端目录的隐藏属性掩码——`Hidden + System`。
    ///
    /// 只设 Hidden 时，资源管理器一旦开启「显示隐藏的项目」，桌面上仍会留下一个
    /// 半透明的文件夹图标（用户实际反馈）。补上 System 后与 `System Volume Information`、
    /// `$RECYCLE.BIN` 同级隐身：默认视图与「显示隐藏的项目」都看不见，
    /// 只有再勾选「隐藏受保护的操作系统文件」才露出。
    /// 属性位属于元数据，0 字节、随时可逆，不产生任何数据块。
    /// </summary>
    public const FileAttributes BackendHideMask = FileAttributes.Hidden | FileAttributes.System;

    /// <summary>
    /// v1.15.2：设置/清除后端目录的隐身属性。启动时隐藏、退出时恢复都走这里，
    /// 保证两个方向用的是同一份掩码（否则很容易出现「加得上、清不掉」）。
    /// </summary>
    public static void SetBackendHidden(string directory, bool hidden)
    {
        try
        {
            var info = new DirectoryInfo(directory);
            if (!info.Exists) return;
            info.Attributes = hidden
                ? info.Attributes | BackendHideMask
                : info.Attributes & ~BackendHideMask;
        }
        catch (Exception ex)
        {
            LogService.Warn($"设置卡片目录隐藏属性失败：{directory}；{ex.GetType().Name}");
        }
    }

    /// <summary>
    /// v1.15.1：给 InPlace 卡片的后端目录打上「隐藏 + 系统」属性（新建目录后立即隐身）。
    /// </summary>
    public static void ApplyBackendAttributes(string directory) => SetBackendHidden(directory, true);
}
