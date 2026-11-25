# 需求-实现对照表（1.1.0 / v3）

状态：✅ 已实现并验证 / ◐ 已实现但受环境或默认口径限制 / ⚠ 需用户最终确认。

## A–E 既有需求（回归）

| 编号 | 需求 | 状态 | 实现与证据 |
|---|---|---|---|
| A1 | 桌面空白处右键“新建大文件夹” | ✅ | HKLM `Software\Classes\DesktopBackground\Shell\DesktopBigFolder`，命令 `--new-folder-at-cursor`；安装日志与注册表实测；菜单在顶层，不在“新建”子菜单（无稳定官方扩展点）。 |
| A2 | 拖入 `.lnk`/文件/文件夹；支持拖出 | ✅/◐ | 原生 OLE `IDropTarget` + `CF_HDROP`；拖入高亮；`IconTile` 拖出 Copy。实拖未做输入注入录屏，路径管线与注册日志已验证。 |
| A3 | 只保存绝对路径引用，不移动/复制/改写原文件 | ✅ | `ReferenceService` 无文件写操作；`--selftest` 加入引用前后 SHA-256 不变；文件夹引用测试 PASS。 |
| B1 | R×C 行优先；M≤N 留空；M>N 前 N−1 大 + 末格 2×2 缩略 N..N+3 | ✅ | `GridLayoutCalculator` 唯一实现；3×3、1×2、2×1、6×6、全部 R×C 抽样 PASS。 |
| B2 | 双击大图标启动，启动前校验路径/存在性 | ✅ | `LaunchService` + `ReferenceService.ValidateForLaunch`；`.lnk` 打开自身保留参数。 |
| B3 | 单击缩略区展开全部条目，可滚动 | ✅ | `ExpandedPanelWindow`；截图 `panel-crop.png`；形态按默认假设。 |
| B4 | 点击桌面空白处收回面板 | ✅ | `DesktopInteractionWatcher` 120ms 按下沿 + 外部点击；不注入 Explorer。 |
| B5 | 单击名字选中，再单击编辑；回车/失焦保存，Esc 取消 | ✅ | `BigFolderCard.OnNameMouseDown/BeginRename/CommitRename`。 |
| B6 | 双击桌面空白隐藏/恢复 | ◐ | 只隐藏本工具卡片，不隐藏系统原生桌面图标；无稳定官方 API，避免未公开 `WM_COMMAND 0x7073`。 |
| C1 | 拖边缘调整 1×2..6×6，按 B1 重排 | ✅ | 8px/16px 透明热区 + `DeriveSize`；松手提交；1×1 自动扩展。 |
| C2 | 卡片空白右键：名字显隐/字号/字体 | ✅ | `ShowFolderMenu`；字号改为 9–30pt 统一选项。 |
| C3 | 系统字体/圆角/强调色/明暗/Fluent 等效 | ✅/◐ | `ThemeService` 读系统设置；未调用未公开模糊 API；卡片底色改由 N2 控制。 |
| C4① | 圆角矩形，半径 12%–18% 短边 | ✅ | `CardMetrics.CornerRadius` 14%；截图。 |
| C4② | 行优先默认 3×3，8 大 + 右下缩略 | ✅ | B1 + 截图 `c4-card-1.1.0.png`。 |
| C4③ | 内边距/格间距/多卡一致 | ✅ | `Padding=8`、`Gap=12`；新建统一 3×3。 |
| C4④ | 缩略 2×2，小图标为大图标 40%–45% | ✅ | `ThumbnailSize` 43% + 越格约束；自测 PASS。 |
| C4⑤ | 名字在卡片下方外部居中，不占网格 | ✅ | `NameRow` 独立行；N4 白字黑阴影；可显隐。 |
| C4⑥ | 悬停/选中/拖入克制高亮 | ✅ | IconTile hover、选中 accent、拖入 accent 细边。 |
| C4⑦ | C4 结构优先，Fluent 材质适配并记录冲突 | ✅ | `docs/assumptions-and-tradeoffs.md`。 |
| D1 | 启动最小化到托盘，不弹主窗口 | ✅ | 无主 Window，`ShutdownMode=OnExplicitShutdown`；托盘。 |
| D2 | 托盘退出/名字显隐/字号/字体；退出彻底释放 | ✅ | `TrayIconService`；`ExitApplication` 对称 Dispose；NIM_DELETE。 |
| D3 | 配置持久化 `%LOCALAPPDATA%\DesktopBigFolder` | ✅ | `ConfigService` 原子写；卸载清理。 |
| D4 | 卸载后不留失效图标；两类失效；无残留 | ✅ | 不移动原文件；Watcher + 校验；卸载清理 HKLM/HKCU/公共快捷方式/数据；实测进程 0、目录/项均消失。 |
| D5 | Explorer 重启/F5 后引用有效 | ✅ | 路径引用不依赖视图序号；`TaskbarCreated` 刷新图标缓存；独立窗口不随 Explorer 销毁。 |
| E1 | 无泄漏/死循环；事件对称注销；禁止忙轮询 | ✅/◐ | 800ms 合并、最多 48 watcher、120ms 按下沿；新增拖放/阴影/参考线/显示事件均注销；长时 soak 未做。 |
| E2 | 不卡顿；不注入；不高频重绘；拖拽节流 | ✅/◐ | 无全局钩子/注入；`RequestApplyBounds` 每渲染帧合并；移动不每事件保存。 |
| E3 | 主程序不提权；不联网；不接受外部路径直接执行 | ✅ | `app.manifest` asInvoker；安装器才提权；无网络 API；路径白名单。 |
| E4 | 全中文注释、命名规范、分层 | ✅ | 新增文件均有文件头/类/方法/关键算法中文注释。 |
| E5 | 单进程、无服务、无大型框架 | ✅ | 单 exe，无服务，无 NuGet 运行时依赖。 |
| E6 | 同类项目调研与 License | ✅ | `desktop_box`（MIT）参考未整体复制；`THIRD-PARTY-NOTICES.md`。 |

## F1–F5 修复

| 编号 | 需求 | 状态 | 实现与证据 |
|---|---|---|---|
| F1 | 双击安装包 UAC 提权；取消无残留；主程序 Medium | ✅ | `PrivilegesRequired=admin`、`{autopf}`；主进程 RID=8192 实测；卸载清理。 |
| F1 用户上下文 | HKCU/快捷方式落到原登录用户/公共位置 | ✅ | 安装器 HKLM + `runasoriginaluser` Run + `{commonprograms}`/`{commondesktop}`；旧 HKCU/HKCU 项清理。 |
| F2 | 字号最高 30pt；两处入口同步；持久化；不遮挡 | ✅ | `NameStyle` 9–30、两处共用列表；自测 31→30、30pt→40DIP；截图 30pt。 |
| F3 | `.lnk`/文件/文件夹拖入；不移动原文件；D4 生效 | ✅/◐ | 原生 `IDropTarget` 注册日志；路径校验/文件夹引用自测；实拖未自动化。 |
| F4 | 桌面右键新建与托盘一致，位置=光标 | ✅ | HKLM 菜单 + `--new-folder-at-cursor` + IPC；光标 (1200,700)→X=1036/Y=518.8；卸载删除。 |
| F5 | 开始菜单可搜索/启动；卸载删除 | ✅ | `{commonprograms}\大文件夹`；安装/卸载日志实测。 |

## N1–N5 新增

| 编号 | 需求 | 状态 | 实现与证据 |
|---|---|---|---|
| N1 | 内部空白拖动移动；持久化；吸附/参考线；与 C1 不冲突 | ✅/◐ | `BigFolderCard` 8px 边缘过滤 + `SnapCalculator` 10px + `SnapGuideWindow`；自测 PASS；实拖/多屏手工未自动化。 |
| N2 | 托盘黑/白主题，即时，持久化 | ✅ | `CardTheme` + `ThemeService.SetCardTheme` + 托盘子菜单；黑/白截图。 |
| N3 | 柔和阴影 + 托盘开关，即时，不扩大命中 | ✅ | `CardShadowWindow` 独立 `WS_EX_TRANSPARENT`；`SetShadowEnabled` 释放/创建；截图阴影可见。 |
| N4 | 名字白字 + 黑色阴影，位置/字号约束 | ✅ | 4 向 1px 深色描边 + 白字 + 黑色 DropShadow；白色主题可读。 |
| N5 | 安装向导桌面图标选项，默认勾选 | ✅ | `desktopicon` task + `{commondesktop}`；默认/取消两场景实测；卸载清理。 |

## 验收清单对应

| # | 状态 | 证据 |
|---|---|---|
| 1 F1 | ✅ | UAC/管理员模式安装、Medium RID=8192、卸载无残留；取消场景未自动化（Inno 标准回滚）。 |
| 2 F1/F4/F5/N5 联动 | ✅ | HKLM、公共开始/桌面、原用户 Run；无管理员账户目录项。 |
| 3 F2 | ✅ | 30pt 两入口、自测、截图、重启配置保持。 |
| 4 F3 | ✅/◐ | 原生注册 + 路径管线 + 文件夹引用；实拖录屏未做。 |
| 5 F4 | ✅ | HKLM + at-cursor + IPC；卸载删除；Explorer 重启未自动化，`SHChangeNotify` 已调用。 |
| 6 F5/N5 | ✅ | 默认/取消两种安装 + 卸载实测。 |
| 7 N1 | ✅/◐ | 吸附算法自测、8px 热区、相对坐标；实拖/多屏手工未自动化。 |
| 8 N2/N3/N4 | ✅/◐ | 黑/白/30pt 截图；主题即时切换/阴影开关代码路径；托盘菜单手工点击未自动化。 |
| 9 回归 | ✅ | B1/C4/A3/D4 selftest 与安装/卸载实测；B6 限制延续。 |
| 10 G4/G5 | ◐ | 无忙循环/网络；事件注销；长时 soak 未做。 |
| 11 交付 | ✅ | 源码中文注释、安装包、README、改动清单、测试记录。 |


## v1.6.0 本轮需求（R1–R5）

| 编号 | 需求 | 状态 | 实现与证据 |
|---|---|---|---|
| R1 | 不同行列组合的卡片圆角统一，以 3×3 为基准 | ✅ | `CardMetrics.BaseCornerRadius = (3×100+2×8)×14% ≈ 44.24`，固定不随行列变化；仅 1×1 保留 `shortSide×45%` 收敛。自测 3 项（3×3 等于基准值、2×2/1×2/6×6 与 3×3 完全一致、不超短边一半）。 |
| R2 | 卡片内可自行拖动图标排序 | ✅ | `IconTile` 拖动上报 → `BigFolderCard` 落点高亮 → `GridLayout.DropTargetIndex`（与 B1 同源）→ `Items.Move` + `OrderChanged` → 防抖写盘。修复 `IsInsideOwnWindow`（原用 `Window.GetWindow` 对独立 `HwndSource` 恒为 null，任何拖动都被判成拖出）。自测 4 项；实机拖动 `[甲,乙,丙] → [乙,丙,甲]` 已核验 `config.json`。 |
| R3 | 卡片之间互斥，不可重叠 | ✅ | `CardOverlapResolver`（最小位移推开、最多 8 轮、推不动即返回）+ `App.PlacementProvider`；拖动中实时推挤（先吸附再互斥，被推开则隐藏参考线），并在拖动提交/改行列/新建/启动加载/分辨率变化后统一解除一次。用窗口矩形（含名字行）。自测 7 项；实机把卡片拖到 `X=436`（重叠 104px）后退回 `X=332`（= 560−228，相切无交集）。 |
| R4 | 展开时以卡片远离屏幕中心的一角为定点、在原位置向屏幕中间扩展 | ✅ | `PanelReveal.ComputeAnchor`（取最远角）+ `ComputePanelRect`（面板同一只角钉在该点、覆盖卡片、尺寸钳进工作区）+ `ComputeStartTransform`（宽高各自缩放，起点精确等于卡片矩形）。`TransformGroup(Scale+Translate)` 取代 `RenderTransformOrigin`。自测 5 项；实机截图确认面板左上角与卡片左上角重合（约 66,66）。 |
| R5 | 修复阴影被画成描边；黑主题旧卡片白描边、新卡片没有 | ✅ | 三层修：投影源由 2px 边框改为实心黑色圆角块；阴影窗口留白 16→36（不再裁切模糊半径 24）；`OpacityMask`+`EvenOdd` 在卡片下方挖洞（不压暗半透明卡片）。描边降到 `0x1A000000`/`0x1CFFFFFF`，`UpdateSelectionVisual` 改为优先取当前调色板（旧卡片不再残留旧描边）。离屏对比 + 实机像素采样（阴影开 84.76 / 关 111.12，远处壁纸 40.65/44.33）与 4 倍放大截图。 |

> 本轮 `--selftest`：**88/88 通过**（新增 19 项，删除 3 条已失效的旧圆角断言）。构建 0 错误 0 警告。
> 产物：`dist/DesktopBigFolder-Setup-1.6.0.exe`（详见 `docs/v10-changelog.md`）。

## v1.7.0 本轮需求（R1–R3）

| 编号 | 需求 | 状态 | 实现与证据 |
|---|---|---|---|
| R1 | 取消“展开全部以窗口形式展示”，改用参考视频的展开动画与展示形式 | ✅ | `ExpandedPanelWindow` 重写为**全屏沉浸视图**：无边框/无标题栏/无滚动条，铺满工作区；背景为**壁纸极小解码再拉伸**的模糊 + `#3A000000` 压暗（`BackdropService`，不截屏以免把自家卡片拍进去）；文件夹名居中放大为标题（字号按屏宽自适应 26–52）；图标散开到宽松网格；底部页码点（单页隐藏）；点空白处/`Esc` 逐瓦片缩回卡片收起。飞入动画为**每瓦片各自** `TransformGroup(Scale+Translate)`，起点=卡片里那一格的图标大小与中心（`ExpandedLayoutCalculator.StartScale/StartOffset/CardSlotCenter`），340ms + 逐个 14ms 延迟。布局纯函数 `Models/ExpandedLayout.cs`（3–8 列自适应、网格居中、自动分页、落点反解）。自测 24 项；实机 3440×1392 截图与日志 `画布=3248×1100 网格=8×2 单元=280×347`。 |
| R2 | 新建一套与参考视频大文件夹视觉相似的皮肤 | ✅ | `CardSkin.Immersive`（默认）：固定圆角 **60 DIP**、描边**完全透明**、更实的磨砂渐变（白 `0xE8→0xDC`、黑 `0xE4→0xD4`）、悬停 `0x24/0x2C`。经 `CardPalette.Skin` 逐张下发（独立 `HwndSource` 收不到资源变更，同 v10 结论）；托盘「卡片皮肤」子菜单切换，`App.SetSkin` 重算调色板 + `ApplyBounds()` + 防抖写盘。自测 3 项（沉浸圆角=60、与行列无关、大于经典）；2 倍放大截图确认无描边与大圆角。 |
| R3 | 展开后的视图内图标支持拖动排序 | ✅ | `ExpandedTile` 上报 `DragStarted/DragMoved/DragDropped/DragCanceled` → 面板显示落点高亮框 → `ExpandedLayoutCalculator.DropTargetIndex`（页首偏移 + 槽位，越界钳制/网格外 −1）→ `folder.Items.Move` + `NotifyItemsChanged` + `LogService` + `OrderChanged` → 防抖写 `config.json`；重排后 `CaptureTileCenters`/`ApplySlideFrom` 让其它图标**滑动让位**（180ms）。拖出视图外仍是“取出”；锁定态 `CanDrag=false`。自测 4 项（页内/第二页偏移/网格外/越界）；实机注入拖动后 `config.json` 由 `[01-报告,02-预算,03-周会,…]` 变为 `[02-预算,03-周会,01-报告,…]`。 |

> 本轮 `--selftest`：**99 PASS / 0 FAIL**（新增 v11 布局与皮肤断言 24 项，删除 v10 中 13 条已被新视图取代的面板动效断言）。构建 0 错误 0 警告。
> 产物：`dist/DesktopBigFolder-Setup-1.7.0.exe`（详见 `docs/v11-changelog.md`）。

> 建议由具备资质的 Windows 平台/软件安全人员对 UAC、Shell 注册、拖放和卸载残留做最终复核。

## v1.8.0 本轮需求（R1–R4）

| 编号 | 需求 | 状态 | 实现与证据 |
|---|---|---|---|
| R1a | 展开背景改用**高斯模糊**，菜单提供**滑块调节半径 0–30px** | ✅ | 新增 `Services/GaussianBlur.cs`（三次盒式滤波近似高斯，σ 由半径反推、BGRA 就地处理、单块临时缓冲）；`BackdropService.CreateWallpaper(radius, screenDip)` 按屏宽一半解码（480–1280）后在该分辨率模糊，半径按“解码宽/屏宽”等比换算；`BackdropService` 半径 ≤0.2 时**原图返回**。托盘新增「高斯模糊半径：N / 30」，`ExpandedPanelWindow.ApplyBlurSettings` **即时重建背景**。自测 5 项：恒等、均匀色块无暗边、亮度守恒 ±15%、半径越大窗口越大、钳制 0–30；实机 0/16/30 三档截图（`v12-blur-0/16/30.png`）。 |
| R1b | 展开时**一并模糊 Windows 任务栏** | ✅ | `DisplayGeometry.TaskbarRectPhysical()`（`Shell_TrayWnd` + `SHAppBarMessage ABM_GETTASKBARPOS`）；`BackdropService.CreateTaskbarStrip` 用 `BitBlt` 抓物理像素 → 同一半径模糊 → 以 `96×dpiScale` DPI 贴回；展开窗口改为铺满**整块屏幕**（含任务栏），内容仍按工作区排布；打开期间改半径复用 `_taskbarCache` 重模糊，收起时清空。托盘可开关。实机 1:1 裁切确认任务栏图标糊成色块（`v12-taskbar-blur.png`）。 |
| R1c | 动画帧率**自动适应当前刷新率** | ✅ | 新增 `Services/FrameRateService.cs`：`GetDeviceCaps(VREFRESH)`（0/1 视为硬件默认、超 30–480 按 60）；面板全部 `DoubleAnimation` 统一经 `Fx()` 设 `Timeline.DesiredFrameRate`（钳 30–240）。日志 `动画帧率：显示器刷新率 60Hz，按 60fps 采样动画。` |
| R2 | 菜单增加**全局圆角弧度滑块**，最大值为当前卡片圆角、可减到 0（直角） | ✅ | 配置 `CornerRadiusScale`（0–1，`AppearanceLimits.ClampCornerScale`）；`CardMetrics.Calculate(..., cornerScale)`：`半径 = 皮肤标准半径 × 缩放`（沉浸 60 / 经典 44.24），保留 `≤短边×0.45`；`CardPalette.CornerRadiusScale` 逐张下发 + 阴影窗口重挖遮罩。托盘「卡片圆角弧度：N px」。自测 4 项（0=直角、0.5=一半、不影响尺寸、非法值退回 1）；实机 0 值截图（`v12-corner-0.png`）。 |
| R3 | 检查**不同显示比例与分辨率**下的一致性并说明适配方案 | ✅ | `app.manifest` 为 `PerMonitorV2`；新增 `Services/DisplayGeometry.cs` 按 `MonitorFromWindow/MonitorFromRect` + `GetMonitorInfo` + `GetDpiForMonitor` 取**该显示器**的整屏/工作区/缩放/刷新率（v1.7 前一律 `SystemParameters.WorkArea`）；展开视图铺满整屏、内容让开任务栏；标题/页码行高与标题字号按屏宽高比例钳制；网格列数按“每列约 300 DIP”推导钳 3–8。自测矩阵 **1366×768 / 1920×1080 / 2560×1440 / 3440×1440 / 3840×2160 × 100/125/150/200%**：网格不越界、单元 180–300、图标 104–190、列数 ≥3、缩放越大列数越少、图标物理尺寸不缩小。适配方案见 `docs/v12-changelog.md` 第 5 节。 |
| R4 | 修复桌面右键「新建大文件夹」被收进「显示更多选项」 | ✅（受 OS 限制） | 动词本就在 `DesktopBackground\Shell` + `Position=Top`。实测 build 26300：**`Shift + 右键` 直接展开经典扩展菜单，本程序项是第一项**（`v12-context-menu-shift.png`）；「显示更多选项」内亦在首位。托盘中加置灰说明并在卡片/托盘菜单保留入口。另加 `--classic-menu=on|off|status` 命令行开关（经典菜单 CLSID 开关在 26300 已失效，已如实标注）。新式一级菜单需 MSIX + `IExplorerCommand`，未打包 exe 无受支持注册点；`ShellNew`+`Command` 实测不枚举。 |

> 本轮 `--selftest`：**115 PASS / 0 FAIL**（v11 的 99 条 + v12 新增 16 条）。构建 0 错误 0 警告。
> 产物：`dist/DesktopBigFolder-Setup-1.8.0.exe`（63.1 MiB，SHA-256 `32b171009cf598382494ee3c4674e40fd38f68253f599e3d8adf74fa56eeef3a`），详见 `docs/v12-changelog.md`。

## v1.8.1 本轮需求（R1）

| 编号 | 需求 | 状态 | 实现与证据 |
|---|---|---|---|
| R1 | 展开后**任务栏与桌面是分别模糊的、接缝处有明确分界线**，要改成“整体一次模糊” | ✅ | 根因：1.8.0 的桌面段取自壁纸文件（半屏宽解码后模糊）、任务栏段取自 `BitBlt` 1:1 截图（物理像素模糊），**内容源、采样率都不同**，且任务栏条上叠了第二层 `#3A000000` 蒙版。改为 `BackdropService.BuildFrame` 在**同一坐标系**里合成整屏一帧（壁纸 `UniformToFill` + 任务栏按其真实 DIP 矩形），`RenderTargetBitmap` 落到半屏宽位图，**只调用一次 `GaussianBlur.Apply`**，输出一张位图铺满整屏；删除 `TaskbarScrim`，整屏共用一层 `Scrim`。任务栏呈现两态：**默认清晰**（展开前截图 1:1 叠回原位）/ **勾选「连任务栏一起模糊」**则参与同一次模糊。`WorkSize`、`TaskbarRectDip` 抽为纯函数（含“必须贴边”的校验，避免多屏混合缩放错位）。配置 `SchemaVersion 6`，v5 一次性迁移到“保持清晰”。自测新增 9 项（分辨率钳制/比例、任务栏映射 100% 与 150%、不贴边不取、跨屏排除、迁移不覆盖用户选择）；实机 3440×1440 截图 `v12.1-backdrop-taskbar-clear.png` / `-blur.png`，1:1 边界裁切 `v12.1-boundary-clear.png` / `-blur.png`。 |

> 本轮 `--selftest`：**124 PASS / 0 FAIL**（v12 的 115 条 + v12.1 新增 9 条）。构建 0 错误 0 警告。
> 产物：`dist/DesktopBigFolder-Setup-1.8.1.exe`（63.1 MiB，SHA-256 `a06cae1f1ec0108aa9746ab7902e8eb46cc7960e25a68d66644448cf34380c07`），详见 `docs/v12.1-changelog.md`。

## v1.9.0 本轮需求（需求 1–9）

| 编号 | 需求 | 状态 | 实现与证据 |
|---|---|---|---|
| R1 | 托盘「大文件夹」菜单项显示版本号 | ✅ | 标题由 `App.AppVersionText`（程序集版本前三段）拼成「大文件夹  1.9.0」；取不到时退化为「大文件夹」。实机截图 `docs/screenshots/v13-tray-menu.png`。 |
| R2 | 安装包双击提示“无法识别的应用”、不申请 UAC，导致无法安装 | ✅ | 根因：Inno 生成的清单是 `asInvoker`，靠自身 `runas` 二次提权，被 SmartScreen/启动方阻断后既不提权也装不了。改为构建后**原地等长** patch 成 `requireAdministrator`（`tools/patch-setup-manifest.py`，长度不变→不动资源目录/节表），UAC 由 Windows 在创建进程时弹出；另补四段 `VersionInfoVersion`、Company/Product/Copyright、`MinVersion=10.0.17763`、`SetupMutex`；`package.ps1` 追加免安装 ZIP（绕开 MOTW）。 |
| R3 | 移除卡片皮肤，只保留大文件夹主题；主题四种（浅色/深色/跟随系统/自动壁纸取色） | ✅ | 删除 `CardSkin` 与托盘「卡片皮肤」；标准圆角固定 60 DIP；`CardTheme{Light,Dark,System,Wallpaper}`；壁纸取色解码 24px 宽取平均色、按亮度 0.58 选浅/深并混色。旧名 `White/Black` 由 `CardThemeJsonConverter` 兼容（否则整份配置作废）。自测覆盖四种取值、越界回落、旧名解析、混色与亮度。 |
| R4 | 卡片背景高斯模糊开关 + 0–30px 滑块（**1.12.0 已移除**） | ⛔ | `BackdropService.CreateCardBrush` 整屏壁纸按半径模糊一次并缓存，卡片只换 `ImageBrush.Viewbox`；托盘「卡片背景」子菜单含开关与滑块。自测覆盖 0/30/NaN 钳制、`NormalizedViewbox` 的中心/越界/屏外三种情形。 |
| R5 | 托盘二级菜单遵循 Win11 规范、统一圆角 | ✅ | `Styles/Fluent.xaml` 重写 `MenuItem` 模板：32px 行高、4px 圆角高亮、3×16 强调色勾选条、Path 箭头、圆角 8 的子菜单弹出层 + 投影；容器 8 圆角 + 1px 描边。截图 `v13-tray-menu.png`。 |
| R6 | 移除「桌面右键菜单使用经典样式」及相关代码 | ✅ | 删除菜单项、`ClassicContextMenuRequested`、`ToggleClassicContextMenu`、`--classic-menu` 入口，以及 `SetClassicContextMenu`/`IsClassicContextMenuEnabled`/`RestartExplorer`。全仓 grep 已无 CLSID `{86ca1aa0…}` 引用。 |
| R7 | 修复展开时屏幕闪一下 | ✅ | 根因：整层从 `Opacity=0` 淡入，前几帧露出清晰桌面；且置顶放在 `Show()` 之后。改为“清晰整屏图垫底 + 模糊层淡入”，`RootLayer` 直接不透明，置顶移到 `SourceInitialized`。截图 `v13-expanded-panel.png`。 |
| R8 | 性能/帧率：动态刷新率导致帧率偏低时固定为屏幕最高刷新率 | ✅ | `DisplayGeometry.DetectMaxRefreshRate()` 枚举同分辨率同色深的显示模式取 `dmDisplayFrequency` 最大值；`FrameRateService` 取 max(当前, 最高) 并夹在 60–240fps，数值变化才写日志。 |
| R9 | 图标遮罩（5 种形状）+ 所有滑块改为参考图样式 | ✅ | `Models/IconMask.cs`（`None` + 5 形状，几何统一生成/缓存/冻结，`OpacityMask` 裁切）；托盘「图标遮罩」一行 5 个预览。滑块改为自绘 `Controls/MiniSlider`（14px 圆角轨道 + 强调色已选段 + 白色圆钮），并强制强调色不透明以修复“填充发灰”。自测含 5 种几何的像素级渲染断言与滑块填充像素断言。 |

> 本轮 `--selftest`：**172 PASS / 0 FAIL**。构建 0 错误 0 警告。
> 产物：`dist/DesktopBigFolder-Setup-1.9.0.exe`（63.1 MiB，
> SHA-256 `f4e1409555ddc20e16fea063db28b7eba5406a0fa5afff14d82ffbc2114239d3`）
> 与 `dist/DesktopBigFolder-1.9.0-portable.zip`（63.1 MiB，
> SHA-256 `7afa8fbaae2853608f14be5ab60ba9358fc9f020c887dccca7b6d6721802aa7f`）。
> 明细见 `docs/v13-changelog.md`、`docs/test-report.md` 第 13 节。
