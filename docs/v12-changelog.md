# 1.8.0（v12）变更记录

主题：**真高斯模糊 + 可调半径、展开时一并模糊任务栏、帧率自适应刷新率、全局圆角弧度、
DPI/分辨率一致性、桌面右键菜单可见性**。

> 版本号：`1.8.0` / `FileVersion 1.8.0.0`；配置文件 `SchemaVersion 5`
> （新增 `PanelBlurRadius`、`BlurTaskbar`、`CornerRadiusScale` 三个字段，缺省自动补齐）。

---

## 1. 展开背景改用真高斯模糊，半径 0–30px 可调

**旧做法**：读壁纸 → `DecodePixelWidth=160` 极小解码 → 放大。这是“通过缩小制造模糊”，
没有半径概念，缩得太狠时色块边界会呈块状，也无法满足“滑块调半径”。

**新做法**（`Services/GaussianBlur.cs` + `Services/BackdropService.cs`）：

- 壁纸按 **屏幕宽度的一半** 解码（钳在 480–1280 px），避免 4K 壁纸每次展开都解一遍原图；
- 在解码分辨率上做高斯模糊：**三次盒式滤波近似**，σ 由所需半径反推
  （`σ = √(n·r²/3 + 1/4) − 1/2`），三遍串联；
- 半径按 `解码宽 / 屏宽` 等比换算，所以屏幕上的视觉模糊半径与滑块值一致；
- **半径 0（或 < 0.2）直接返回原图**，逐像素不变（自测断言：`SequenceEqual` 成立）；
- 通道按 BGRA 就地处理，只用一块临时缓冲，每轮水平/垂直“源/目标互换”，
  4K 全屏三级模糊在本机约 30–60 ms，只在展开时算一次。

滑动条在托盘：**高斯模糊半径：16 / 30 px**（步进 1）。改动即时生效：
`ExpandedPanelWindow.ApplyBlurSettings` 会重建背景，不必收起再展开。

## 2. 展开时连任务栏一起模糊

任务栏是独立的顶层窗口（`Shell_TrayWnd`），WPF 无法对它施加效果，只能“抓下来模糊后贴回原位”：

- `DisplayGeometry.TaskbarRectPhysical()` 用 `FindWindow("Shell_TrayWnd")` + `SHAppBarMessage(ABM_GETTASKBARPOS)`
  取任务栏物理矩形（自动隐藏/找不到时返回 null，退回不贴条）；
- `BackdropService.CreateTaskbarStrip` 用 `BitBlt` 抓这块像素 → 同一半径模糊 →
  以 `96×dpiScale` 的 DPI 贴回屏幕坐标，**1:1 DIP 显示不再二次缩放**；
- 展开窗口本身改为**铺满整块屏幕**（含任务栏），内容区仍按工作区计算，
  所以“任务栏被一起模糊”而不是“整块被盖住”；
- 顺序上必须在 `Show()` 之前抓取，否则抓到的是自己的像素。视图打开后若再改半径，
  复用打开时缓存的那一份像素重新模糊（`_taskbarCache`），收起时清空；
- 托盘可关掉：**展开时模糊任务栏**。

## 3. 动画帧率自动适应当前刷新率

- `Services/FrameRateService.cs`：`GetDeviceCaps(VREFRESH)` 取当前显示器刷新率
  （0/1 视为“硬件默认”，超出 30–480 一律按 60 处理）；
- 所有面板动画的 `Timeline.DesiredFrameRate` 统一设为该刷新率，钳在 **30–240**；
- 日志打点：`动画帧率：显示器刷新率 60Hz，按 60fps 采样动画。`
- 原因：WPF 默认按 60fps 采样，144Hz 屏上动画会被“降采样”成不均匀的步进；
  按刷新率采样后每帧都有位移，滚动/飞入更顺。

## 4. 全局圆角弧度滑块（0 → 当前皮肤标准圆角）

- 配置项 `CornerRadiusScale`（0–1，`AppearanceLimits.ClampCornerScale`）；
- `CardMetrics.Calculate(..., cornerScale)`：`半径 = 皮肤标准半径 × 缩放`，
  沉浸皮肤标准 60 DIP、经典 44.24 DIP，**0 = 直角**；仍保留 `≤ 短边×0.45` 的收敛，避免退化形状；
- 只影响圆角，不改卡片尺寸/命中区域，所以切换时只重下色调色板 + `ApplyBounds`（阴影窗口的圆角遮罩同步）；
- 托盘：**卡片圆角弧度：60 px**（0 = 直角，最大值为当前皮肤的标准圆角）。
  因为是相对缩放，切皮肤后同一滑块位置观感一致（新皮肤圆角更大 → 上限自动变大）。

## 5. DPI / 分辨率一致性（适配方案）

**结论：所有几何常量都是 DIP，窗口按 PerMonitorV2 声明，缩放只改变物理像素密度，不改变视觉比例。**

- `app.manifest` 声明 `PerMonitorV2`：系统不会对整窗做位图拉伸，125%/150% 下文字与图标依旧锐利；
- `DisplayGeometry`（新增）：按 `MonitorFromWindow` / `MonitorFromRect` 取**当前显示器**的
  `rcMonitor`（整屏）、`rcWork`（工作区）、`GetDpiForMonitor` 的有效缩放、刷新率，
  并换算到该显示器的 DIP 坐标系——v1.7 之前一律用 `SystemParameters.WorkArea`（主屏 + 系统 DPI），
  副屏或混合缩放时展开视图会错位；
- 展开视图铺满 `BoundsDip`（整屏，含任务栏），内容用 `WorkAreaMargin` 让开任务栏；
  标题行高 `Height×0.13`（110–220）、页码行 `Height×0.08`（70–120）、
  标题字号 `Width×0.016`（26–52），全部按 DIP 比例算，不写死像素；
- 网格列数按“每列约 300 DIP”推导并钳在 3–8：1920 DIP → 6 列、3440 DIP → 8 列、窄屏 → 3 列；
  单元 180–300、图标 104–190，同样全是 DIP；
- 自测矩阵（`v12 所有分辨率与缩放…`）：1366×768 / 1920×1080 / 2560×1440 / 3440×1440 / 3840×2160
  × 100%/125%/150%/200%，断言**网格不越界、单元宽 180–300、图标 104–190、列数 ≥3**，
  以及“缩放越大列数越少、图标物理尺寸不缩小”。

**已知限制**：卡片窗口坐标存储与相对位置回算仍以主显示器工作区为基准空间，
多显示器**混合 DPI** 下把卡片拖到不同缩放的副屏，位置可能有一次偏移（不会丢卡片，会被钳回可见区）。

## 6. 桌面右键菜单

问题：Win11 把未打包程序的 Shell 动词统一折叠进「显示更多选项」。

实测（Windows 11 build 26300，新式菜单）：

| 入口 | 结果 |
|---|---|
| 桌面右键 → 显示更多选项 | 「新建大文件夹」在**最上面**（`Position=Top`，带本程序图标）|
| **Shift + 右键** | 直接展开经典扩展菜单，「新建大文件夹」是**第一项** |
| 托盘右键 / 卡片右键 | 均有「新建大文件夹」 |

- 托盘加了一条**置灰说明**：「桌面右键：Shift + 右键 可直接看到「新建大文件夹」」；
- 保留「桌面右键菜单使用经典样式」开关（写 `HKCU\Software\Classes\CLSID\{86ca1aa0-…}\InprocServer32`），
  但实测 **build 26300 已不再响应**这个 CLSID（开关置上、重启资源管理器后仍是新式菜单），
  所以标签改为「（旧版 Windows 有效）」，不再宣称能解决新式菜单；
- 新增命令行入口（自动化验证 + 托盘图标注册失败的兜底）：
  `DesktopBigFolder.exe --classic-menu=on|off|status`。
- 为什么不做“塞进新式菜单”：新式一级菜单只接受 **MSIX/稀疏包里的 `IExplorerCommand`**，
  未打包的便携 exe 没有受支持的注册点；`ShellNew` + `Command`（“新建”子菜单）在
  build 26300 上实测**不枚举**（注册结构对齐 `Folder\ShellNew` 的 `MenuText`/`ItemName` 也不行）。

## 7. 顺手修掉的问题

1. `Shell_NotifyIcon` 补 `CharSet.Unicode`：`NOTIFYICONDATA` 里的 `szTip` 是 `ByValTStr`，
   ANSI 编组会把中文提示语转成本地代码页；
2. 托盘图标注册失败时**换 uID 重试**一次，并把 Win32 错误码、任务栏窗口是否存在写进日志
   （本机自动化会话里 `NIM_ADD` 返回 `ERROR_ACCESS_DENIED(5)`，加号后仍失败 → 属该会话限制，
   日志现在能一眼区分“环境拒绝”和“代码写错”）；
3. 启动日志补 `elevated=True/False`：托盘与拖放问题多数先要确认完整性级别。

---

## 自测与验证

| 项 | 结果 |
|---|---|
| 构建 | 0 错误 0 警告 |
| `--selftest` | **115 PASS / 0 FAIL**（v11 的 99 条 + 新增 16 条：模糊恒等/均匀色块无暗边/亮度守恒/半径越大窗口越大、圆角 0 与 0.5 与非法值、模糊半径钳制、5 分辨率 × 4 缩放矩阵） |
| 实机（3440×1440 @100%） | 半径 0 背景清晰、16 中等、30 强模糊；任务栏图标糊成色块（`v12-taskbar-blur.png`）|
| 圆角 0 | 卡片四角为直角（`v12-corner-0.png`）|
| 右键菜单 | Shift+右键首项即「新建大文件夹」（`v12-context-menu-shift.png`）|
| 产物 | `dist\publish\DesktopBigFolder.exe` 68.5 MiB，SHA-256 `667c8a22c5c01c99a17b2b7fe93e49ee16c664d2bcd83878c5ba2476e3365c5d`<br>`dist\DesktopBigFolder-Setup-1.8.0.exe` 63.1 MiB，SHA-256 `32b171009cf598382494ee3c4674e40fd38f68253f599e3d8adf74fa56eeef3a` |

## 截图

| 文件 | 内容 |
|---|---|
| `v12-blur-0.png` | 半径 0：背景与任务栏均清晰（模糊的恒等态）|
| `v12-blur-16.png` | 半径 16：默认观感 |
| `v12-blur-30.png` | 半径 30：最强模糊 |
| `v12-taskbar-blur.png` | 任务栏区域 1:1 裁切，图标已糊成色块 |
| `v12-corner-0.png` | 圆角滑块拉到 0 的直角卡片 |
| `v12-context-menu-shift.png` | Shift+右键：首项「新建大文件夹」 |
| `v12-context-menu-modern.png` | 新式菜单的「新建」子菜单（确认未收录本程序项）|
