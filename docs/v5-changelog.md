# v5 变更记录：收纳模型重构（引用 + 隐藏 → 保管库）

版本：1.2.0
日期：2026-11-14
范围：收纳方式、拖出手势、卸载安全、配置迁移；B1 显示规则、C4 视觉骨架、F1 权限模型不变。

---

## 1. 现象与根因

### 1.1 拖入大文件夹后，桌面图标“肉眼上没消失”

**根因不是刷新，而是机制本身失效。**

- 旧实现只给桌面源项加 `Hidden` 属性（`Services/DesktopIconService.cs` 的 `TryHideItem`）。
- 本机实测：`HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\Hidden = 1`，
  即资源管理器开启了“显示隐藏的文件、文件夹和驱动器”。
- 在这种设置下，`Hidden` 文件仍然显示（只是图标变淡），所以无论怎么 `SHChangeNotify` 都不会消失。
- 运行日志可以作为交叉证据：`已隐藏桌面源项：spacedesk DRIVER Console.lnk` 成功，
  但用户仍能看到该图标。
- 附加缺陷：`C:\Users\Public\Desktop` 普通权限不可写属性，公共桌面条目永远无法隐藏。

结论：**“隐藏属性”不是可靠的隐藏手段**，要真正让图标消失，只能让文件离开桌面目录。

### 1.2 拖出时弹“源文件名与目标文件名相同”

**根因：把桌面上的文件当成“另一个位置的文件”再复制一次。**

- 旧实现（`Controls/IconTile.cs`）：`DragDrop.DoDragDrop(this, new DataObject(DataFormats.FileDrop, new[]{Item.SourcePath}), DragDropEffects.Copy)`。
- 条目所在的桌面路径就是拖放目标目录，拖动本质是“把文件复制到它自己所在的文件夹”，
  Windows 必然报同名冲突；即使确认，也会多出一份副本。
- 另：全仓库检索 `File.Copy`/`File.Move`，除配置文件原子写入外没有任何文件操作，
  所以旧版本**确实不是复制文件**，问题只出在拖出这一步的语义错误。

---

## 2. 新模型：保管库（Vault）

| 维度 | 旧（1.1.0） | 新（1.2.0） |
|---|---|---|
| 桌面项存放 | 原地不动 | 移入 `%LOCALAPPDATA%\DesktopBigFolder\Vault\<folderId>\` |
| 桌面图标 | 设 `Hidden`（受文件夹选项影响） | 文件已不在桌面，必然消失 |
| 移动方式 | 无 | 同卷 `File.Move`/`Directory.Move`（原子重命名，不复制内容） |
| 跨卷 | 不涉及 | 直接拒绝并降级为“引用 + 隐藏” |
| 拖出 | OLE Copy（会弹同名窗、产生副本） | 本进程自绘拖拽，松手即“移回桌面并从视图移除” |
| 退出程序 | 恢复属性、保留标记 | 全部移回桌面、保留“应收纳”标记 |
| 启动 | 按标记重新隐藏 | `Reconcile` 核对后再收纳 |
| 卸载 | 直接删数据目录 | **先把 Vault 文件移回桌面，再删数据目录** |

不变式（`Services/VaultService.cs` 类注释同步写明）：

1. 只有 `SourcePath` 指向真实存在的文件时条目才有效；
2. `OriginalPath` 永远是“该文件在桌面上的路径”，用于还原与重新收纳；
3. 任何还原都按“不覆盖”原则：目标同名则 `名称 (2).ext`，绝不覆盖用户后建的文件；
4. 任何删除都只针对“已经移空的自身目录”，不做递归删除。

---

## 3. 改动文件清单与关键代码位置

| 文件 | 改动 |
|---|---|
| `src/DesktopBigFolder/Models/AppConfig.cs` | 新增 `ItemStorage` 枚举；`IconReference` 增加 `Storage`/`OriginalPath`/`VaultRelativePath`/`InVault`；`SchemaVersion` → 4 |
| `src/DesktopBigFolder/Services/VaultService.cs` | **新增**。`TryStore`（移入）、`TryRestore`（还原，含 `keepStorage` 语义）、`Reconcile`（启动核对 + 旧条目迁移 + 孤儿目录回收）、`BuildUniquePath`、`IsSameVolume`、`TryMovePath`、`ResolveVaultPath` |
| `src/DesktopBigFolder/Services/AppPaths.cs` | 新增 `VaultDirectory` |
| `src/DesktopBigFolder/Services/ConfigService.cs` | `Normalize`：v4 迁移，缺 `VaultRelativePath` 的 Vault 条目回落为 Reference，避免启动核对误判 |
| `src/DesktopBigFolder/App.xaml.cs` | 新增 `_vault`；`AddFiles`→`StoreItem`；新增 `TakeOutItem`；`RemoveItemFromFolder`/`OnItemDraggedOut`/`OnReferenceRemoved`/`DeleteFolder` 改为“还原 + 移除”；启动 `Reconcile` 早于 `RemoveInvalidAll`；两个退出路径 `RestoreAll(keepStorage: true)`；新增 `--restore-vault` |
| `src/DesktopBigFolder/Controls/IconTile.cs` | 拖出改为鼠标捕获 + 幽灵窗口；新增 `TakeOutRequested`；`FinishDrag` 只在窗口外松手时取出；Esc/丢失捕获取消 |
| `src/DesktopBigFolder/Views/DragGhostWindow.cs` | **新增**。置顶、鼠标穿透、不抢焦点、不进 Alt+Tab 的跟随窗口 |
| `src/DesktopBigFolder/Views/BigFolderCard.xaml.cs` | 订阅 `TakeOutRequested`，事件语义改为“取出” |
| `src/DesktopBigFolder/Views/ExpandedPanelWindow.xaml.cs` | 展开面板同步改为同款拖出手势 |
| `src/DesktopBigFolder/Native/NativeMethods.cs` | 新增 `SHCNE_UPDATEDIR`、`NotifyDirectoryChanged`、`AddExtendedStyle`（复用已有 `WS_EX_*` 常量） |
| `src/DesktopBigFolder/Services/SelfTestRunner.cs` | 新增 8 条保管库用例 |
| `installer/DesktopBigFolder.iss` | 版本 1.2.0；新增 `ReclaimVault`/`IsDirectoryEmpty`，卸载删目录前先还原所有用户 hive 的 Vault |
| `package.ps1` | 安装包文件名改为从 iss 读取 `MyAppVersion`，不再写死 |
| `README.md` | 第 5 节重写为“收纳模型与失效防护”；补充限制与数据路径 |

关键代码位置：

- 移入：`VaultService.TryStore`（`DesktopIconService.IsOnDesktop` 门禁、`IsSameVolume` 门禁、`BuildUniquePath` 防覆盖）
- 还原：`VaultService.TryRestore`（`keepStorage` 区分“取出”与“退出”）
- 启动核对：`VaultService.Reconcile`（四分支 + 旧 `HiddenByApp` 条目迁移到保管库）
- 拖出手势：`IconTile.BeginDrag/FinishDrag/IsInsideOwnWindow`
- 卸载回收：`installer/DesktopBigFolder.iss` 的 `ReclaimVault`

---

## 4. 兼容与迁移

1. **配置**：`SchemaVersion` 3 → 4。旧条目默认 `Storage = Reference`，文件从未被移动过，加载后行为与 1.1.0 完全一致。
2. **旧收纳条目**：`HiddenByApp = true` 的条目在启动核对时自动迁入保管库（一次迁移，成功即清标记），
   用户不需要重新拖一遍。
3. **回退**：把 1.2.0 换回 1.1.0 前，请先执行 `DesktopBigFolder.exe --restore-vault`，
   否则 1.1.0 不认识 `Vault` 条目，会把这些条目当作失效引用清掉（文件本身仍在保管库目录，不会丢失）。
4. **卸载**：无论版本，卸载器都会先还原 Vault 再删数据目录；`--restore-vault` 也可单独调用。

---

## 5. 验证

| 项 | 结果 |
|---|---|
| `dotnet build -c Release -r win-x64` | 通过，无错误无警告 |
| `build.ps1`（发布 + `--selftest`） | 自测 **PASS，48 项全绿** |
| 新增保管库用例 | 移入后原位置不存在、文件进入保管库、记录原始路径、同名不覆盖、还原回原路径、退出还原保留标记、启动核对重新收纳、同卷判定 —— 全部 PASS |
| `package.ps1`（Inno Setup 6.0.5） | 编译成功，产出 `dist/DesktopBigFolder-Setup-1.2.0.exe`（63.1 MiB）及 `.sha256` |
| 卸载脚本 | Pascal `ReclaimVault` 编译通过；行为需在真机卸载流程中验证 |

### 仍需在目标机手工确认（自动化环境无法替代）

1. **真实拖入**：从资源管理器把 `spacedesk DRIVER Console.lnk` 拖进卡片，确认桌面图标直接消失，
   且 `%LOCALAPPDATA%\DesktopBigFolder\Vault\<id>\` 下出现该文件。
2. **真实拖出**：把图标拖到卡片外松手，确认**不弹同名窗**、桌面出现图标、大文件夹内条目消失。
3. **退出/重启**：退出程序后桌面图标应全部回来；再启动应重新收纳且顺序不变。
4. **卸载**：卸载前先在卡片里放一个真实文件，卸载后确认它回到了桌面而不是被删。
5. **UAC**：双击安装包仍应弹管理员权限申请（`PrivilegesRequired=admin` 未改动）。

> 安全、提权与卸载兼容性结论：**建议由具备资质的 Windows 平台 / 软件安全人员最终复核**。
> 尤其建议复核本版本新增的“移动用户桌面文件”行为与卸载前的还原逻辑。
