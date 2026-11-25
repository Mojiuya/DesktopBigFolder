# v1.9.0（v13）变更说明

本版按 8 项需求逐条实现，彼此独立、互不影响。配置结构升到 **SchemaVersion 7**
（旧配置自动迁移，条目与外观设置全部保留）。

---

## 1. 托盘菜单标题带版本号

托盘菜单第一行从「大文件夹」改为 **「大文件夹  1.9.0」**。

- 版本号来自程序集（`App.AppVersionText` 读 `Assembly.GetName().Version` 的前三段），
  与安装包、exe 文件属性同源，不存在“界面写 1.9.0、文件属性是 1.9.1”的不一致。
- 取不到版本时退化为「大文件夹」，不会出现空白标题。

## 2. 安装包不再“无法识别 / 不弹 UAC”

**根因**：Inno Setup 生成的 `setup.exe` 清单固定是 `asInvoker`，靠它自己在启动时
`ShellExecute(runas)` 二次提权。这条路径一旦被系统或启动方阻断（SmartScreen /
智能应用控制 / 下载器的“直接运行”），用户看到的就是「提示无法识别的应用，也没有 UAC」，
安装器随后以普通权限写 Program Files 失败。

**改法**：构建后把安装包的 PE 清单改成 `requireAdministrator`
（`tools/patch-setup-manifest.py`，**原地等长替换**：把 `level="asInvoker"` 后面的
12 个空格换成一个空格，正好抵消 `requireAdministrator` 多出的 11 个字符，
资源目录大小、节表、文件偏移全都不变，不可能破坏 Inno 的引导数据）。
于是 UAC 由 **Windows 在创建进程时**弹出，不再依赖 Inno 的二次启动。

配套：

- `VersionInfoVersion` 补成四段（`1.9.0.0`），并补上 Company / ProductName / Copyright，
  文件属性不再显示“版本信息损坏”；
- `MinVersion=10.0.17763`：低于支持的系统会给出明确提示，而不是含糊的“无法运行”；
- `SetupMutex`：连点两次安装包不会同时跑起两个安装器；
- `package.ps1` 额外产出 **免安装 ZIP**：解压即用；从网上下载的 exe 带
  “Mark of the Web”，SmartScreen 可能拦住它，压缩包解压后的文件不带这个标记。

## 3. 移除卡片皮肤，主题扩为四种

- 删除 `CardSkin`（经典 / 沉浸）以及托盘里的「卡片皮肤」子菜单；
  只保留一套「大文件夹」外观：**标准圆角 60 DIP、无描边、半透明磨砂表面**。
- 主题改为四种：**浅色 / 深色 / 跟随系统 / 自动壁纸取色**。
  - 跟随系统：读 `AppsUseLightTheme`；
  - 自动壁纸取色：解码当前壁纸（24px 宽）取平均色，按相对亮度 0.58 决定浅底/深底，
    并把卡片底色混向该色相（混入 80% 白/黑，压住饱和度，避免荧光色）。
    取不到壁纸（纯色桌面）时自动退回“跟随系统”。
- 旧配置里的 `"White"` / `"Black"` 由 `CardThemeJsonConverter` 读成 `Light` / `Dark`，
  写回时用新名字；**旧配置文件不会因为改名而整份作废**（否则 10 个条目会一起丢失）。
- 菜单/对话框仍跟随系统明暗，与卡片主题解耦。

## 4. 卡片背景高斯模糊（开关 + 0–30px 滑块）

托盘 →「卡片背景」：

- **背景高斯模糊**勾选项：关掉回到原来的半透明渐变（零成本）；打开后卡片底色换成
  “壁纸对应区域模糊后的像素”，看起来像一块真的磨砂玻璃；
- **模糊半径**滑块 0–30 DIP，无级调节。

实现：`BackdropService.CreateCardBrush(radius, cardScreenRect, display)`
把整屏壁纸按半径模糊**一次**并缓存，每张卡片只用 `ImageBrush.Viewbox` 取自己那块屏幕区域；
卡片移动时只改 Viewbox（两个 double），不重新做高斯模糊。

取舍：取的是壁纸而不是实时截屏，所以卡片底下的**其它窗口**不会被采样——
卡片本来就贴在桌面上，它下方只有壁纸，这个近似与真实观感一致，
也避免了持续截屏的开销与隐私问题。

## 5. 托盘二级菜单遵循 Win11 规范

`Styles/Fluent.xaml` 里的 `MenuItem` 模板整体重写：

- 行高 32、左右内边距 11/9；
- 悬停是 **4px 圆角**的悬浮块（左右各留 2px），不再是整行灰色方底；
- 勾选项用左侧 3×16 的**强调色竖条**（Win11 开关型菜单项的做法），不用 √；
- 子菜单箭头是 Path 画的 chevron，子菜单弹出层圆角 8 + 柔和投影 + 4px 内边距；
- 分隔线 1px、上下各留 5px，菜单容器圆角 8、1px 描边。

## 6. 移除「桌面右键菜单使用经典样式」

按需求删除该菜单项、`ClassicContextMenuRequested` 事件、App 里的切换逻辑与
`--classic-menu` 命令行入口，以及 `ShellIntegrationService` 里写 CLSID
（`{86ca1aa0-…}`）的 `SetClassicContextMenu` / `IsClassicContextMenuEnabled` /
`RestartExplorer` 三个方法。程序不再写任何与右键菜单**样式**相关的注册表键。

## 7. 修复展开时屏幕闪一下

**根因**：展开视图原本从 `RootLayer.Opacity = 0` 淡入。淡入的前几帧是半透明的，
用户看到的是**清晰桌面**，随后才被模糊背景盖住——主观上就是“闪了一下”。
另外置顶动作原来放在 `Show()` 之后补一次 `SetWindowPos`，会让已可见的窗口重排 Z 序，
DWM 可能因此重绘一帧。

**改法**：

- 背景改为**两层**：同一帧的**清晰**整屏图垫底（`BackdropSharp`），模糊图在上面淡入
  （0 → 1，220ms）。首帧就铺满屏幕，屏幕上永远不会出现“真实桌面”的空档；
- `RootLayer` 不再从全透明淡入，直接 `Opacity = 1`；
- 置顶移到 `SourceInitialized`（首帧之前），不再在可见后改 Z 序。

## 8. 帧率固定为屏幕最高刷新率

`DisplayGeometry.DetectMaxRefreshRate()` 枚举该分辨率、同色深下的所有显示模式，
取 `dmDisplayFrequency` 的最大值；`FrameRateService` 取“当前刷新率”和“最高刷新率”
的较大者，并夹在 **60–240fps**。

原因：Windows 11 的动态刷新率（DRR）在画面静止时会把面板降到 60Hz，
原来只读“当前刷新率”的机器会按 60fps 做动画，165Hz 屏反而更顿。
现在 DRR 降频时仍按面板能力的最高刷新率采样。

## 9. 图标遮罩 + 参考图样式的滑块

### 图标遮罩

托盘 →「图标遮罩」→ 一行 5 个形状（与参考图一致）：
**圆角方形 / 小圆角方形 / 叶形 / 超椭圆 / 圆形**，另有「无（保留原始图标）」。
默认「无」，升级后视觉不变。

- 几何由 `IconMaskGeometry.Build(mask, size)` 统一生成、按尺寸缓存并冻结；
- 图标用 `OpacityMask` 裁切（不是 `Clip`）：边缘有一像素抗锯齿，图标边是圆润的而不是锯齿；
- 卡片内图标、缩略格、展开视图的图标同时生效，形状完全一致；
- 只改显示，不改文件、不改布局尺寸。

### 滑块

新增自绘控件 `Controls/MiniSlider`：14px 圆角轨道 + 强调色已选段 + 白色圆形滑块
（参考图样式），按下列表位置跳值、拖动实时更新。

- 不用 WPF `Slider` 的 `ControlTemplate`：菜单在弹出层里，`DynamicResource` 与模板部件
  解析都不稳定，实测会出现“已选段填充消失”；自绘图元没有这个问题。
- 强调色做两道保护：DWM 的 `ColorizationColor` 自带 alpha（常见 `0xC4`），半透明强调色
  叠在浅色菜单上会淡成灰——强制不透明；近乎中性色或过亮时换标准蓝，
  保证已选段与轨道永远有足够对比。

---

## 配置迁移（SchemaVersion 6 → 7）

| 字段 | 变化 |
|---|---|
| `Skin` | 删除；旧值被反序列化忽略，不需要迁移代码 |
| `CardTheme` | `White/Black` → `Light/Dark`（数值 0/1 不变），新增 `System`(2)、`Wallpaper`(3) |
| `CardBlurEnabled` / `CardBlurRadius` | 新增，默认 `true` / 16 |
| `IconMask` | 新增，默认 `None` |

旧配置里的其它字段（10 个条目、模糊半径、圆角、开机启动等）全部保留。

## 验证

- 构建：0 错误 0 警告；
- `--selftest`：**172 PASS / 0 FAIL**（含 5 种遮罩几何的“渲染到像素”断言、
  自绘滑块的“已选段真的有颜色”断言、旧主题名解析、四种主题、卡片模糊取样区域、
  帧率与 DPI 矩阵等）；
- 实机（3440×1440 @100%，Windows 11 build 26300）：卡片磨砂玻璃、5 种遮罩、
  展开视图、Win11 风格托盘菜单截图见 `docs/screenshots/v13-*.png`。

## 产物

| 文件 | 体积 | SHA-256 |
|---|---|---|
| `dist\publish\DesktopBigFolder.exe` | 68.5 MiB | `c35ade487019ed946d6d135801a437a7720b559d48ec38618d8e2e02e64bf8d2` |
| `dist\DesktopBigFolder-Setup-1.9.0.exe` | 63.1 MiB | `f4e1409555ddc20e16fea063db28b7eba5406a0fa5afff14d82ffbc2114239d3` |
| `dist\DesktopBigFolder-1.9.0-portable.zip` | 63.1 MiB | `7afa8fbaae2853608f14be5ab60ba9358fc9f020c887dccca7b6d6721802aa7f` |

安装包编译后已执行清单修正（`requireAdministrator`，文件长度未变），并用 innoextract
`-t` 复核过内嵌安装数据完整（能正常列出 4 个文件）。

构建 0 错误 0 警告；`--selftest` 172 PASS / 0 FAIL（目录版与单文件版）。

## 涉及文件

新增：`Models/IconMask.cs`、`Models/CardThemeJsonConverter.cs`、`Controls/MiniSlider.cs`、
`tools/patch-setup-manifest.py`、本文档。
改动：`Models/AppConfig.cs`、`Models/CardMetrics.cs`、`Services/ThemeService.cs`、
`Services/BackdropService.cs`、`Services/FrameRateService.cs`、`Services/DisplayGeometry.cs`、
`Services/TrayIconService.cs`、`Services/ConfigService.cs`、`Services/ShellIntegrationService.cs`、
`Services/SelfTestRunner.cs`、`Views/BigFolderCard.xaml(.cs)`、`Views/BigFolderWindow.cs`、
`Views/ExpandedPanelWindow.xaml(.cs)`、`Controls/IconTile.cs`、`Controls/ExpandedTile.cs`、
`Styles/Fluent.xaml`、`App.xaml.cs`、`Native/NativeMethods.cs`、`installer/DesktopBigFolder.iss`、
`package.ps1`、`src/DesktopBigFolder/DesktopBigFolder.csproj`。
