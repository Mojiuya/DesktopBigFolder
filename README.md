# 大文件夹（DesktopBigFolder）1.20.1

Windows 11 / Windows 10 桌面图标收纳工具：把快捷方式、普通文件、文件夹收进一个 Fluent 风格的大文件夹卡片。

> **纯 AI 开发声明**：本项目**全部由 AI 编写**——需求分析、架构设计、源代码、测试脚本与文档均由大语言模型（WorkBuddy）生成与迭代，人类仅负责提出需求、体验与验收反馈。
>
> **参考与引用**：本项目以 MIT License 开源（见 [LICENSE](LICENSE)）。使用的第三方组件、参考的同类开源项目及各自许可证见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)，主要包括：
> - [.NET 8 / WPF](https://github.com/dotnet/runtime)（MIT）——应用运行时与 UI 框架；
> - [Inno Setup 6.0.5](https://jrsoftware.org/isinfo.php) 及 [ChineseSimplified.isl](https://github.com/jrsoftware/issrc/blob/is-6_0_5/Files/Languages/Unofficial/ChineseSimplified.isl)——安装包制作与简体中文向导（构建期工具）；
> - [desktop_box](https://github.com/kof2000git/desktop_box)（MIT，Copyright (c) 2026 kof2000git）——同类桌面收纳项目，仅参考其公开的桌面层窗口、失效监听与图标提取思路，未复制其源码。

## 1. 安装（F1 / F4 / F5 / N5）

1. 双击 `DesktopBigFolder-Setup-1.20.1.exe`，Windows 会弹出 **UAC 管理员权限** 对话框；确认后安装，取消则安全退出。
2. 安装器以管理员权限运行，把程序安装到 `Program Files\DesktopBigFolder`，并写所有用户可见的桌面右键菜单。
3. **主程序仍以普通权限（`asInvoker`，Medium 完整性）常驻**。这不是可选项：Windows UIPI 会阻止普通权限的 Explorer 向高完整性窗口投递 OLE 拖放消息；若主程序也提权，F3 拖放会再次失效，同时扩大安全面。
4. 向导提供两个选项：
   - “开机时自动启动”（默认勾选）；
   - “创建桌面快捷方式”（默认勾选，可取消）。
5. 安装器把开始菜单放到所有用户公共程序组，把桌面快捷方式放到所有用户公共桌面；这样提权安装也不会写进管理员账户的桌面。
6. 安装器的“开机启动”通过 `runasoriginaluser` 写**原登录用户**的 HKCU Run，不会写进管理员账户。
7. 开始菜单会创建“大文件夹”和“卸载 大文件夹”；程序启动后只在通知区域显示托盘图标，不弹出主窗口。

> 安装包未做商业代码签名，SmartScreen 可能提示“未知发布者”。请用 `dist/DesktopBigFolder-Setup-1.20.1.exe.sha256` 核对。
>
> 安全、提权与卸载兼容性结论建议由具备资质的 Windows 平台 / 软件安全人员最终复核。

## 2. 使用

### 2.1 安装后如何新建大文件夹

1. 安装完成后程序不弹主窗口，只在通知区域（任务栏右下角）驻留一个「大文件夹」托盘图标。
2. **在桌面空白处右键 →「新建大文件夹」**，即可在鼠标位置创建一张大文件夹卡片；
   也可以在托盘菜单里点「新建大文件夹」。
3. 把桌面上的快捷方式、文件或文件夹拖进卡片即可收纳；把卡片里的图标拖出卡片松手，即取回桌面。

### 2.2 所有功能都在托盘菜单

程序的**全部设置与操作都集中在托盘图标右键菜单**：右键通知区域的「大文件夹」图标，即可使用
新建大文件夹、显示文件夹名字、名称大小、名称字体、文件夹阴影、主题 / 卡片形式 / 模糊数值 /
图标形状 / 圆角、开机启动、隐藏与锁定大文件夹、退出等全部功能。
卡片自身的右键菜单只对单张卡片生效（打开、在资源管理器中显示、展开全部、从大文件夹移除等）。

## 3. 文件与隐私

- 配置与引用索引：`%LOCALAPPDATA%\DesktopBigFolder\config.json`
- 保管库（被收纳的真实文件）：`%LOCALAPPDATA%\DesktopBigFolder\Vault\<大文件夹Id>\`
- 日志：`%LOCALAPPDATA%\DesktopBigFolder\logs\`（本地，不联网）
- 运行配置：安装器写 HKLM 的桌面右键菜单；主程序写原用户 HKCU 的开机启动项（仅安装器任务或托盘开关）。
- **不采集、不上传任何路径、文件名或行为数据；没有任何网络请求。**
- 主程序不请求管理员权限；安装器/卸载器按 F1 请求 UAC 提权；不做 DLL 注入/全局键盘钩子/Explorer 代码注入。

## 4. 收纳模型与失效防护（核心）

### 4.1 为什么从“只存路径”改成“保管库”

1.1.0 及更早版本只把桌面源文件设为 `Hidden` 属性。这条机制有两个硬伤：

1. **依赖用户的文件夹选项**。当资源管理器勾选了“显示隐藏的文件、文件夹和驱动器”
   （`HKCU\...\Explorer\Advanced\Hidden = 1`）时，被设为隐藏的桌面图标只会**变淡**而不会消失；
2. **公共桌面不可写**。`C://Users//Public//Desktop` 普通权限无法改属性，条目只能留在桌面。

因此 1.2.0 改为把桌面项真实移入保管库：文件离开桌面目录，图标必然消失，
且与任何资源管理器设置无关。`Hidden` 属性只作为无法移动时的降级手段保留。

### 4.2 保管库的位置与不变式

| 项 | 值 |
|---|---|
| 根目录 | `%LOCALAPPDATA%\DesktopBigFolder\Vault`（不在桌面，不会多出可见文件夹） |
| 单视图目录 | `Vault\<大文件夹 Id>\原始文件名`，同名依次 `名称 (2).ext` |
| 移动方式 | 同卷 `File.Move` / `Directory.Move`（原子重命名，不复制内容）；跨卷直接拒绝并降级为引用 |
| 配置字段 | `Storage`（Reference / Vault）、`OriginalPath`、`VaultRelativePath` |
| 不变式 | 只有 `SourcePath` 指向真实存在文件时条目才有效；`OriginalPath` 永远是“桌面上的路径” |

生命周期：

- **拖入**：移入保管库 → 桌面图标消失；
- **拖出 / 移除**：移回 `OriginalPath`（重名自动加序号，绝不覆盖）→ 从视图移除；
- **删除大文件夹**：先把该视图所有条目移回桌面，再删除视图；
- **退出程序**：全部移回桌面（否则程序不在时桌面会空），配置保留“应收纳”标记；
- **再次启动**：`Reconcile` 逐条核对——保管库有文件则保持收纳；保管库没有、桌面有则重新收纳；
  两边都没有则移除失效条目；两边都有同名文件则保留保管库副本、绝不动桌面新文件；
- **配置里已不存在的视图目录**：启动时把其中文件尽量移回桌面，避免文件被孤立在保管库。

### 4.3 D4：三类失效如何同时覆盖

1. **卸载第三方程序后的桌面残留**：本工具不创建第三方快捷方式；N5 的桌面快捷方式指向本工具自身，卸载时由安装器删除。
2. **大文件夹内指向已不存在目标的条目**：每个条目登记 `SourcePath`，`.lnk` 另解析 `TargetPath`。启动、展开、拖入前都做路径规范化 + 存在性校验；`FileSystemWatcher` 只监听条目源/目标所在目录（事件驱动、800ms 合并、最多 48 个目录），目标被卸载/删除后立即移除条目，界面不出现空图标。
3. **卸载本工具**：安装器先执行 `DesktopBigFolder.exe --shutdown` 请求进程干净退出；
   卸载器在删除任何数据目录**之前**，会遍历所有已加载用户配置，把
   `%LOCALAPPDATA%\DesktopBigFolder\Vault` 内的文件逐个移回该用户桌面（重名自动加序号，
   只移动不删除，非空目录保留），随后才删除数据目录。这一步是 1.2.0 的强制约束——
   顺序颠倒会连同被收纳的用户文件一起删掉。也提供 `DesktopBigFolder.exe --restore-vault`
   供脚本化还原。

> 安全与卸载兼容性结论建议由具备资质的 Windows 平台/软件安全人员最终复核。

## 5. 已知限制

- 开发/验证环境为 Windows 11（10.0.26300）。Windows 10 22H2 仅做 API 兼容性设计（WPF/.NET 8、无 Win11 独占 API），**未在真实 Win10 机器上完成安装/卸载回归**。
- **公共桌面条目无法隐藏**：`C:\Users\Public\Desktop` 下的快捷方式普通权限不可写，本程序只能成功隐藏当前用户桌面的条目；公共桌面条目拖入后仍会留在桌面（日志会记录“隐藏桌面源项失败”，程序不移动、不删除原文件）。
- **拖放与提权的实测边界**：本机自动化环境无法向交互桌面注入真实拖拽，也无法代替你点击 UAC；因此“从 Explorer 实拖到卡片”“双击安装包的 UAC 弹窗”“主题/阴影/名字背景的视觉效果”需在目标机手工各做一次确认。已完成的自动验证见 `docs/v4-changelog.md` 第 4 节。
- 卡片的层级策略是“Z 序最底 + owner 为桌面”：点击卡片不会覆盖其他应用，但 `Win+D` 显示桌面时卡片可能随普通窗口一起最小化；这是不侵入 Explorer 的代价。
- 卡片位置仍以**主显示器工作区**为基准；保存了相对工作区偏移，分辨率/任务栏变化时会回算并钳制，但跨屏拖动到副屏的完整多显示器摆放未实现。
- v1.11.0 起已移除“双击桌面隐藏图标”，因此不再涉及 `HideIcons` 的刷新问题。
- **桌面右键菜单在 Win11 新式菜单里仍需一次点击**：未打包程序无法把自己塞进新式一级菜单
  （那需要 MSIX/稀疏包 + `IExplorerCommand`）。本程序的做法是：动词注册在 `DesktopBackground\Shell`
  并 `Position=Top`，因此「显示更多选项」里它在最上面；**`Shift + 右键` 可直接展开经典扩展菜单，它是第一项**。
  1.9.0 已移除“经典样式”开关：它改变整个系统的菜单样式，且 build 26300 起系统不再响应那个 CLSID。
  Shell 仍没有稳定的官方扩展点向“新建”子菜单追加任意命令（`ShellNew` + `Command` 实测不枚举）。
- 卡片材质为半透明 Fluent 等效卡片，**未调用未公开的窗口模糊 API**；主题切换只改卡片底色，不改变系统 Mica/亚克力。
- 仅支持本机绝对路径（固定/可移动盘），拒绝 URL、UNC、`shell:` 与 Shell 虚拟项；互联网快捷方式 `.url` 不支持。
- `.lnk` 的目标必须是可解析且存在的本地文件/目录；部分 Store 应用/特殊 Shell 快捷方式可能被视为无效而跳过（日志会写明原因）。
- 安装包未做商业代码签名；如果 Windows 提示“无法识别的应用”，可直接用同目录的
  `DesktopBigFolder-1.20.1-portable.zip`（解压即用；压缩包里的文件不带“Mark of the Web”，
  不会被 SmartScreen 拦截）。安装包体积约 58 MB（.NET 8 自包含单文件），RAM 与磁盘占用见 §6。单文件 exe 需要可写的 `%TEMP%` 解包目录；在受限 TEMP 环境中启动会立即退出，可设置环境变量 `DOTNET_BUNDLE_EXTRACT_BASE_DIR` 指向可写目录。
- **1.3.0 新增行为**：原桌面位置是 `C:\Users\Public\Desktop` 且当前用户无写权限时，
  拖出会回退到**用户桌面根目录**（`%USERPROFILE%\Desktop`）并在日志中写明；
  文件不会丢失，但落点与原始公共桌面不同。
- 安装包 `Setup.exe` 的内嵌 manifest 是 `asInvoker`——这是 Inno Setup 6.0.5 的固定行为
  （已用 `PrivilegesRequired=admin` / `=lowest` 两个最小安装包实测对比，manifest 字节一致）。
  提权由 `Setup.e32` 解包后通过 `ShellExecuteEx("runas")` 发起，因此 UAC 弹窗出现在
  SetupLdr 之后。若双击没有弹 UAC，请改用右键“以管理员身份运行”。
- 本节涉及的 **GUI 动效、拖动时实时重排、UAC 弹窗时机**三项无法在无交互桌面的自动化环境中验证
  （该环境下 WPF 连 `HwndSubclass` 都无法挂载），需在目标机人工确认。
- **1.7.0 展开视图的限制**：
  - 背景是**当前壁纸的静态模糊**（读取 `SPI_GETDESKWALLPAPER` 指向的图片后极小解码再拉伸），
    没有调用未公开的窗口模糊 API；使用动态壁纸（Wallpaper Engine、幻灯片轮播）时，
    背景可能与眼前壁纸不一致，程序会在无壁纸时退回强调色压暗渐变。
  - 图标网格按 3–8 列自适应：超宽屏（如 3440）一页可放 8×5，观感与参考视频“一屏少量图标”不同；
    要贴近手机观感，可把窗口放在窄屏或使用 3 列的窄分辨率。
  - 翻页是离散的（滚轮/方向键/页码点），**没有触控板横向滑动的惯性**。
  - 展开视图铺满**主显示器的工作区**（`SystemParameters.WorkArea`，与卡片摆放、吸附同一基准），
    不是“鼠标所在那块屏”；多显示器下副屏保持原样，卡片本身也只在主屏摆放（既有约束）。
- **1.8.0 的限制**：
  - 模糊是对**壁纸文件**做的，不是对“眼前画面”做实时模糊（不调用未公开的窗口模糊 API）：
    动态壁纸/幻灯片轮播时背景仍可能与当前画面不符；无壁纸时退回强调色压暗渐变。
  - 任务栏是**展开前抓的一次截图**（无论“保持清晰”还是“一起模糊”）：展开期间时钟不跳分、
    通知不弹出、图标没有悬停反馈；自动隐藏任务栏（只剩细边）时不叠加任务栏。
  - 任务栏自带亚克力底色，所以“保持清晰”模式下贴回的那一条比周围略暗——这是真实任务栏的样子，
    不是拼接接缝。
  - 帧率自适应取的是**主显示器**刷新率（`GetDeviceCaps(VREFRESH)`）。多显示器不同刷新率时，
    以主屏为准，动画在副屏上可能被上/下采样。
  - 卡片坐标与相对位置回算仍以主显示器工作区为基准；多显示器**混合 DPI** 下把卡片拖到
    不同缩放的副屏，位置可能有一次偏移（会被钳回可见区，不会丢卡片）。
  - 托盘图标注册在部分会话/机器上会被系统拒绝（`Shell_NotifyIcon` 返回 `ERROR_ACCESS_DENIED`，
    本机自动化会话即如此）。程序会换 uID 重试一次并把错误码、任务栏窗口是否存在写进日志；
    若仍失败，可用命令行入口操作：`--classic-menu=on|off|status`、`--new-folder-at-cursor`。
- **安全、提权与卸载兼容性结论建议由具备资质的 Windows 平台 / 软件安全人员最终复核。**

## 6. 构建

### 6.1 环境

- Windows 10 22H2+ / Windows 11
- .NET 8 SDK（8.0.4xx）
- Inno Setup 6.0.5+（仅打包时需要）
- PowerShell 5.1+

本仓库的验证环境使用工作区内的便携 SDK 和 Inno Setup（`tools/`，不随安装包发布）。普通开发者可直接使用已安装的 `dotnet` 和 `iscc`，或设置：

```powershell
$env:DOTNET_ROOT = "C:\Program Files\dotnet"
$env:PATH = "C:\Program Files\Inno Setup 6;$env:PATH"
```

### 6.2 一键构建

```powershell
# 生成 dist\publish\DesktopBigFolder.exe
.\build.ps1

# 生成 dist\DesktopBigFolder-Setup-1.20.1.exe + SHA-256
.\package.ps1
```

构建脚本会：
1. 生成 `Assets/app.ico`（如缺失）；
2. `dotnet publish` 为 `win-x64` 自包含单文件；
3. 运行 `DesktopBigFolder.exe --selftest`，检查 B1、C4、F2、N1、N2/N3 默认值、路径安全、
   保管库移入/还原/同名不覆盖/启动核对，以及 A3 哈希自检；
4. 调用 Inno Setup 编译安装包并计算 SHA-256。

### 6.3 单独运行

```powershell
.\dist\publish\DesktopBigFolder.exe
```

无参数启动只显示托盘；`--new-folder` 新建卡片；`--new-folder-at-cursor` 在鼠标位置新建；`--shutdown` 请求现有实例退出；`--selftest` 无 UI 自测；`--restore-vault` 把保管库文件全部移回桌面后退出（卸载/修复用）；`--register-startup=1|0` 供安装器以原用户写/删 Run 项。

## 7. 第三方来源与 License

| 组件 | 用途 | License | 来源 |
|---|---|---|---|
| .NET 8 / WPF | 运行时与 UI 框架（自包含打包） | MIT | https://github.com/dotnet/runtime 、https://github.com/dotnet/wpf |
| Inno Setup 6.0.5 | 生成安装包（构建期） | Inno Setup License | https://jrsoftware.org/isinfo.php |
| ChineseSimplified.isl | 安装向导简体中文（构建期） | 随 Inno Setup / 翻译文件许可 | https://github.com/jrsoftware/issrc |
| desktop_box（MIT） | 同类开源项目调研与互操作思路参考；未整体复制 | MIT | https://github.com/kof2000git/desktop_box |

完整版权声明见 `THIRD-PARTY-NOTICES.md`。本项目自身代码采用 MIT License，见 `LICENSE`。

## 8. 安全建议

- 只从可信来源获取安装包，并核对 SHA-256。
- 本项目运行时不联网、不采集数据；安装器/卸载器按 F1 请求管理员权限，主程序保持普通权限。
- 安装/卸载异常时，请附上 `%LOCALAPPDATA%\DesktopBigFolder\logs\app.log`（本地日志可能含本机路径，请自行脱敏）。
- **建议由具备资质的 Windows 平台/软件安全人员对安装包、UAC 提权、Shell 集成、拖放和卸载残留做最终复核。**
