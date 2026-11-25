# v4 增量改动、根因与验证记录

> 版本：1.1.0（在现有工程上增量修改，未重写架构、未更换技术栈、未新增第三方依赖）
> 工作目录：`E:\Deepseek Workspace\Desktop folder`
> 安全、提权与卸载兼容性结论建议由具备资质的 Windows 平台 / 软件安全人员最终复核。

## 0. 本轮起点：工程当时无法编译

接手时 `dotnet build` 直接失败（5 个错误），已随本轮一并修好：

| 位置 | 错误 | 处理 |
|---|---|---|
| `Native/ShellContextMenu.cs` | 缺 `using System.IO;`（`File.Exists`/`Directory.Exists` 未定义） | 补 using |
| `Native/ShellContextMenu.cs` | `ref IID_IShellFolder` 使用了静态只读字段（CS0199） | 先复制到局部变量再 `ref` |
| `Native/NativeMethods.cs` | 缺 `VK_RBUTTON` | 新增常量 |

## 1. 三个缺陷的根因与修复

### 缺陷 1：主题切换只对“新建”的大文件夹生效

**根因**：卡片不是 `Window`，而是挂在独立 `HwndSource` 上的 `UserControl`。
WPF 在 `Application.Resources` 的值被替换时，只向 `Application.Windows` 集合中的窗口树
广播 `ResourcesChanged`；独立 `HwndSource` 不在该集合里，视觉树收不到通知，
`{DynamicResource CardBackgroundBrush}` 不会重新求值。
新卡片在创建时首次求值，所以拿到的是新画刷——这正好解释“只有新建的才变色”。

**修复**：
- `ThemeService` 新增 `CardPalette`（背景/描边/文字/次级文字/悬停/缩略区六种画刷），
  在 `ApplyCardResources()` 中与资源字典同源生成；
- `BigFolderCard.ApplyTheme(CardPalette)` 直接赋本地值并重建网格（含缩略区、图标悬停色）；
- `IconTile.ApplyPalette()` 同步图标名字/占位符/悬停色；
- `App.SetCardTheme` 对**每一张已存在的卡片**调用 `window.SetTheme(palette)`；
- 窗口创建时也先把调色板传进去，避免首帧用默认色再跳一次。

### 缺陷 2：部分图标拖不进大文件夹（例：`spacedesk DRIVER Console`）

**先排除“路径校验”**：写了一个临时诊断程序（复用 `ShortcutResolver` + `ShellCom`），
枚举用户桌面与公共桌面共 **94 个条目**（含 spacedesk），解析失败数 = **0**。
说明 `.lnk` 目标解析、绝对路径、存在性校验都不是原因，问题在“拖拽传输”这一层。

**定位到的三个真实原因与处理**：

1. **只认 `CF_HDROP`**：部分 Shell 拖拽源（开始菜单、搜索结果、带 AppUserModelID 的
   快捷方式、某些第三方 Shell 扩展）只提供 `Shell IDList Array`。
   原实现 `DragEnter` 直接返回 `DROPEFFECT_NONE`，现象就是“拖过去不亮、松手没反应”。
   → `CardDropTarget` 增加 `CFSTR_SHELLIDLIST` 解析（CIDA → `ILCombine` +
   `SHGetPathFromIDList`），两种格式都取不到路径时把拖拽源提供的格式写入日志。
2. **提权即 UIPI 拦截**：若主程序被以管理员权限启动（高完整性），Explorer（Medium）
   无法向它投递 OLE 拖放，**所有**图标都拖不进来。
   → 启动时用 `OpenProcessToken`/`GetTokenInformation` 检测提权，检测到就通过
   `explorer.exe` 以普通权限重启一次；重启失败则写明确警告日志，其余功能照常。
3. **静默跳过**：重复项、目标失效项原来直接 `continue`，用户看不到任何原因。
   → `ReferenceService.AddPaths` 新增 `onSkipped(path, reason)`，App 写入日志。

### 缺陷 3：最新新建的大文件夹名字上有一层半透明背景

**两个真实成因，都已修**：

1. **内联重命名编辑框滞留**：新建卡片会自动进入重命名。卡片窗口是独立
   `HwndSource`，如果它当时没拿到键盘焦点，`NameEditor` 永远收不到
   `LostKeyboardFocus`，编辑框（`MenuBackgroundBrush` 底色 + 强调色描边）
   就一直盖在名字上——视觉上正是“半透明背景”，并且只有刚新建的那一张有。
   → 新建时先 `ActivateForInput()`；同时增加两道保险：`IsKeyboardFocusWithinChanged`
   与 `WM_ACTIVATE(WA_INACTIVE)` 都会提交重命名。
2. **阴影窗口 Z 序反转**：`SetWindowPos(card, HWND_BOTTOM)` 把卡片压到最底层后，
   原本贴在卡片下面的阴影窗口反而跑到卡片**之上**；那道 24px 模糊黑边正好压住
   卡片下沿与名字文字，看起来就是名字的“半透明底”。
   → `SendToBottom()` 每次置底后都调用 `_shadow.PlaceBehind()` 把阴影贴回卡片正下方。

## 2. 十项功能的落点

| # | 需求 | 实现位置 | 状态 |
|---|---|---|---|
| 1 | 双击桌面隐藏所有图标/文件/文件夹/大文件夹，只留任务栏与壁纸 | `Services/DesktopIconService.cs`（HKCU `HideIcons`，保存原值）、`App.OnDesktopDoubleClicked`、`Services/DesktopInteractionWatcher.cs`（UIA 判空白处） | 已有实现，本轮补 `SHCNF_FLUSH` + 广播 `WM_SETTINGCHANGE`，让 Explorer 立即刷新 |
| 2 | 窗口永久置底，不覆盖其他程序 | `Views/BigFolderWindow.WndProc`（`WM_WINDOWPOSCHANGING` 改 `HWND_BOTTOM`）、`SendToBottom()`、`ApplyBounds()` 全部走 `HWND_BOTTOM` | 已有实现，本轮修阴影跟随 |
| 3 | 图标右键菜单包含原本的 Windows 右键菜单项 | `Native/ShellContextMenu.cs`（`Show` 支持 `topCommands`/`bottomCommands` 合并进同一 HMENU）、`App.ShowItemMenu` | 本轮重写：由“二级更多子菜单”改为**单层菜单内联** |
| 4 | 拖入后桌面图标隐藏、拖出后恢复 | `DesktopIconService.TryHideItem/TryRestoreItem`、`App.AddFiles/OnItemDraggedOut` | 已有实现，本轮修“退出保留标记 → 重启重新隐藏”的连续性 |
| 5 | 托盘菜单：大文件夹内图标名字显示/隐藏 | `TrayIconService.BuildMenu`「显示图标名字」+ `BigFolderCard.SetShowItemNames` | 已有实现 |
| 6 | 托盘菜单：锁定所有大文件夹 | `TrayIconService`「锁定所有大文件夹」+ `App.ToggleLock` + `BigFolderCard.SetLocked` | 已有实现（禁止移动/缩放/重命名/删除/拖入拖出） |
| 7 | 托盘菜单：文件夹名字黑色背景无级透明度 | `TrayIconService.BuildNameBackgroundMenu`（0–100 连续滑块）、`BigFolderCard.ApplyNameBackground` | 已有实现（0% = 完全透明） |
| 8 | 单击大文件夹后 `Delete` 删除 | `BigFolderCard.OnCardPreviewKeyDown` + `App.DeleteFolder`（带确认框） | 已有实现，本轮补焦点获取 |
| 9 | 托盘菜单取消逻辑符合常规程序 | `TrayIconService` 的前台窗口 + 鼠标按键轮询看门狗；`App.CreateWindow` 中点击卡片也收起菜单 | 已有实现，本轮补“点击本程序卡片也收起” |
| 10 | 双击安装包由 UAC 申请管理员权限 | `installer/DesktopBigFolder.iss`：`PrivilegesRequired=admin`、`DefaultDirName={autopf}`、主程序 `asInvoker` | 配置已就位，见第 4 节验证说明 |

## 3. 改动文件清单（关键位置）

| 文件 | 改动 |
|---|---|
| `Native/ShellContextMenu.cs` | 补 `using System.IO`；修 `ref` 静态 Guid；新增自定义菜单项插入与返回值协议（`ResultCancelled`/`ResultNativeInvoked`/`ResultFailed`） |
| `Native/CardDropTarget.cs` | 新增 `Shell IDList Array` 解析（CIDA/ILCombine/SHGetPathFromIDList）；拖拽格式日志；拖放成功路径日志 |
| `Native/NativeMethods.cs` | 新增 `VK_RBUTTON`、`SHCNF_FLUSH`、`HWND_BROADCAST`、`WM_SETTINGCHANGE`、`BroadcastSettingChange`、`SetForegroundWindow`、提权检测（`IsProcessElevated`） |
| `Services/ThemeService.cs` | 新增 `CardPalette` 与 `Palette` 属性；`ApplyCardResources` 同源生成调色板 |
| `Views/BigFolderCard.xaml.cs` | 新增 `ApplyTheme`/`ApplyPalette` 通路、`CommitRenameIfEditing`、失焦提交、`Rebuild` 重置重命名状态、缩略区用调色板 |
| `Views/BigFolderWindow.cs` | 构造参数新增 `palette`、`SetTheme`、`ActivateForInput`、`SendToBottom` 后重新贴阴影、`WM_ACTIVATE` 提交重命名 |
| `Controls/IconTile.cs` | 新增 `ApplyPalette`、悬停画刷缓存 |
| `Services/DesktopIconService.cs` | `TryRestoreItem/RestoreAllItems` 新增 `keepFlag`；`TryHideItem` 修正“标记为真但属性已恢复”的重隐藏；通知加 `SHCNF_FLUSH` + 广播 |
| `Services/ReferenceService.cs` | `AddPaths` 新增 `onSkipped`，逐条给出拒绝原因 |
| `Services/SelfTestRunner.cs` | 新增 4 项自测：桌面判定、重复拖入必须给出原因 |
| `App.xaml.cs` | 提权检测与普通权限重启、主题逐卡下发、图标菜单内联原生项、`RemoveItemFromFolder` 抽取、退出保留 HiddenByApp 标记、点击卡片收起托盘菜单、`--version` 读程序集 |
| `README.md` | 3.1/3.3/3.5/3.6/3.7/3.8/3.9 与第 6 节已知限制同步更新 |
| `docs/v4-changelog.md` | 本文件 |

## 4. 验证记录

| 项 | 方法 | 结果 |
|---|---|---|
| 编译 | `dotnet build -c Release -r win-x64` | 通过（0 error） |
| 发布 | `build.ps1`（win-x64 自包含单文件） | 通过，`dist/publish/DesktopBigFolder.exe` 68.4 MiB |
| 无 UI 自测 | `DesktopBigFolder.exe --selftest` | **PASS**，40 项检查全绿（B1 全组合、C4 尺寸、F2 字号、N1 吸附、路径安全、A3 哈希、功能 4 桌面判定与重复拒绝） |
| 桌面条目解析诊断 | 临时程序枚举用户桌面 + 公共桌面 | 94 项，解析失败 0 项（含 `spacedesk DRIVER Console`）——据此排除“路径校验”为拖不进原因 |
| 安装包 | `package.ps1 -SkipBuild` | `dist/DesktopBigFolder-Setup-1.1.0.exe` 63.1 MiB + SHA-256 校验文件 |
| 安装包提权声明 | 读取编译产物内嵌清单 | 见下方“未能在本环境验证的项”第 2 条 |

### 未能在本环境验证的项（不静默跳过，明确说明）

1. **真实拖拽（Explorer → 卡片）**：本机自动化环境无法向交互桌面注入真实鼠标拖拽；
   强行模拟会改动你当前桌面的图标状态。已验证的是“路径解析 + 原生 `IDropTarget` 注册 +
   两种拖拽格式解析”三段代码路径与日志输出，端到端仍需你在目标机拖一次。
   若仍失败，请把 `%LOCALAPPDATA%\DesktopBigFolder\logs\app.log` 里
   `拖放收到 N 个路径` / `拖放未取到可用路径；拖拽源提供的格式：…` 两行发我。
2. **双击安装包的 UAC 弹窗**：`installer/*.iss` 已设 `PrivilegesRequired=admin`；
   但编译产物 `Setup.exe` 的**静态清单**声明的是 `asInvoker`（Inno Setup 的既定机制：
   由安装器自身在启动时按 `PrivilegesRequired` 发起提权），本环境无法代替你点击 UAC
   完成端到端确认。请在目标机双击一次确认弹窗；如未弹窗而是直接失败，
   请改用右键“以管理员身份运行”并回报。
3. **主题 / 阴影 / 名字背景的视觉效果**：本轮修复涉及独立窗口的 Z 序与资源下发，
   需要肉眼确认。建议手工检查：托盘切黑/白主题看**旧卡片**是否一起变；新建一张卡片后
   看名字上是否还有底色；开关“文件夹阴影”看名字区域是否被阴影压到。

## 5. 关于“能否全部在虚拟机里开发调试”

结论：**本轮不具备条件，仍在本机执行**，原因是：
- 当前会话没有可用的虚拟化工具与 Windows 镜像，创建/驱动 VM 需要管理员操作与重启，超出本会话能力；
- 构建与自测本身是隔离的（自测用独立数据目录 `build/selftest-data`，不写你的
  `%LOCALAPPDATA%`、不动注册表、不动桌面文件）；
- 真正会改动系统的只有“安装/卸载”和“交互式手动验证”，这两类我都**没有**在你的机器上执行。

如果你愿意搭一台 Win10/Win11 虚拟机，我可以把构建、`--selftest`、安装/卸载回归全部放到
VM 里跑；本仓库的 `build.ps1` 已支持“工作区便携 SDK + 本地 NuGet 源”，在干净的 VM 里
只需 `.NET 8 SDK + Inno Setup 6` 即可复现。
