# v11 变更记录（1.7.0）：全屏沉浸展开、沉浸皮肤、展开视图内拖动排序

本轮依据一段参考视频（`VID_20261115_113454.mp4`，手机端 3 秒录屏）重做“展开”这件事：
旧实现是**桌面上的一个浮层窗口**（有标题栏、关闭按钮、`ScrollViewer` + `WrapPanel` 滚动列表），
与参考视频里“整屏接管、壁纸模糊、其余图标隐去、文件夹名居中放大”的观感完全不同。

两项需求：

1. 取消窗口化的展开形式，改用参考视频的展开动画与展示形式，并新增一套与参考视频观感相似的皮肤；
2. 展开后的视图内，图标也要能拖动排序。

---

## 一、视频里到底是什么

用 `ffmpeg` 抽帧（582×1280、2.72s、30fps、27 帧）逐帧查看，关键帧：

| 帧 | 内容 |
|---|---|
| `f001` | 桌面：3×3 磨砂圆角大文件夹，名字在卡片**下方** |
| `f006` | 点击后：**其它桌面图标整体淡出**、壁纸被模糊、该文件夹的图标向屏幕中央收拢 |
| `f007` / `f008` | 展开态：**居中大标题**（就是文件夹名）、下方**宽松网格**的图标、**底部页码点** |
| `f014` | 稳定态：标题略上移，图标带名字，间距很大，背景始终是模糊壁纸 |

四条可执行结论：

1. 展开是**整屏接管**（不是弹窗），没有标题栏、没有关闭按钮、没有滚动条；
2. 背景 = **同一张壁纸的模糊** + 一层压暗，不是纯色也不是实时截屏；
3. 标题 = 文件夹名，字号大、居中、带投影；
4. 图标从**原卡片的位置飞出去**，逐个落位，同时底部出现页码点。

---

## 二、把窗口换成全屏沉浸视图

### 2.1 旧实现为什么必须整个换掉

旧面板是 `Window` + `PanelBorder`（带标题栏、“×” 按钮、`ScrollViewer` + `WrapPanel`），
问题不只是“长得不像”：

- 标题栏/关闭按钮与参考视频的沉浸感直接冲突，而且点击背景无法“一眼看出可以点空白收起”；
- `WrapPanel` 按固定图标尺寸流式排列，**无法表达“宽松网格 + 分页”**，也无法反解“鼠标落在第几格”；
- 展开动画依赖 `PanelReveal` 算“面板矩形”，只是把窗口放大，做不到“图标从卡片里飞出来”。

### 2.2 新结构（`Views/ExpandedPanelWindow.xaml`）

```
Window（无边框 / 允许透明 / 置顶 / 手动定位，铺满工作区）
└ Grid RootLayer                            ← 点空白处 = 收起
  ├ Rectangle BackdropFill                  ← 无壁纸时的强调色压暗渐变兜底
  ├ Image     BackdropImage                 ← 极小解码的壁纸 + 高质量拉伸 = 模糊背景
  ├ Rectangle Scrim  #3A000000              ← 压暗层
  └ Grid（三行）
    ├ RowDefinition TitleRow    140 → 按屏高自适应
    │  └ TextBlock TitleText                 ← 文件夹名，居中、白色、带 DropShadow
    ├ RowDefinition *                        ← Canvas SlotCanvas（图标瓦片，左右留 96）
    └ RowDefinition FooterRow    86 → 自适应
       └ StackPanel PageDots                 ← 页码点（单页时自动隐藏）
```

**背景为什么不用截屏模糊**：截屏会把本程序自己的卡片、以及随后要淡出的桌面图标一起拍进去，
并在动画期间持续过期。改为读 `SPI_GETDESKWALLPAPER` 拿到壁纸路径，
用 `BitmapImage` 以 `DecodePixelWidth = 160` 极小尺寸解码再高质量拉伸——解码成本可忽略，
放大后的模糊程度正好接近参考视频；没有壁纸时退回强调色压暗渐变（`BackdropService`）。

**尺寸自适应**：`ApplyChromeMetrics()` 按工作区算标题行高（`Height × 0.13`，钳 110–220）、
页脚行高（`Height × 0.08`，钳 70–120）、标题字号（`Width × 0.016`，钳 26–52），
超宽屏与 1080p 都不会出现过大的标题或过窄的网格。

### 2.3 网格布局收敛为纯函数（`Models/ExpandedLayout.cs`）

参考视频是手机竖屏固定 3 列；桌面屏宽得多，固定 3 列会把十几个图标排成一条竖线、两侧大片空白。
所以列数按“每列期望宽度”推导，而不是硬编码：

```csharp
public const double ColumnUnitWidth = 300;   // 1920 → 6 列，3440 → 8 列，窄屏 → 3 列
public const double MinCellWidth = 180;
public const double MaxCellWidth = 300;
public const double GridDensity  = 1.45;     // 网格约占内容区宽度 69%
public const double CellAspect   = 1.24;     // 单元高宽比（图标 + 名字行）
public const double IconRatio    = 0.6;
public const int    MinColumns = 3, MaxColumns = 8, MaxRows = 5;
```

有一处关键修正：行数不能只按“装得下几行”算。

```csharp
int rowsFit    = Math.Clamp((int)Math.Floor(height / cellHeight), 1, MaxRows);
int rowsNeeded = count <= 0 ? 1 : (int)Math.Ceiling(count / (double)columns);
int rows = Math.Clamp(Math.Min(rowsFit, Math.Max(1, rowsNeeded)), 1, MaxRows);
```

只按 `rowsFit` 算，12 个条目在超宽屏会被排进 3 行、第 3 行只有 4 个，
网格整体上移、底部空出一片——**取两者的较小值**后，12 条只占 2 行，`OriginY` 居中，视觉才平衡。

同文件提供四个反解函数，翻页与拖动排序都复用：`PageOf`、`SlotCenter`、`SlotFromPoint`
（落在网格外返回 −1，拖到标题/页脚时保持上一个落点）、`DropTargetIndex`（页首偏移 + 槽位，再钳制）。

### 2.4 飞入动画：每个图标从卡片里的那一格飞出去

不缩放整个面板（那是“窗口放大”，不是参考视频的效果），而是让**每个瓦片各自**做变换：

```csharp
RenderTransform = new TransformGroup { Children = { _scale, _offset } };
RenderTransformOrigin = new Point(0.5, 0.5);   // 以自身中心为基准
```

起点由两个纯函数算出：

| 函数 | 作用 |
|---|---|
| `StartScale(cardIconSize, iconSize)` | 卡片里的图标大小 ÷ 展开后的图标大小，钳在 `0.08–1.0`（不允许先放大再回缩） |
| `StartOffset(cardSlotCenter, slotCenterInContent)` | 让**中心**对齐：卡片里那一格的中心 − 展开网格里的目标中心 |
| `CardSlotCenter(cardBounds, columns, index, visibleLargeCount)` | 由卡片矩形反推第 `index` 格的中心；超出卡片可见大图标数（缩略区/溢出）的条目统一从卡片中心出发 |

时间轴：根层 180ms 淡入；标题 40ms 起 260ms 淡入 + 320ms 位移（`Y: 18 → 0`）；瓦片 40ms 起
340ms 缩放/平移 + 180ms 淡入，**每个再依次延迟 14ms**（参考视频里就是依次落位的手感）。
收起走同一路径的反向：瓦片 240ms 缩回卡片（逐个 6ms 延迟），标题 160ms 淡出，根层 220ms 淡出，
淡出完成后才 `Hide()` 并复位全部渲染状态。

### 2.5 交互

| 操作 | 行为 |
|---|---|
| 单击卡片（含空白处） | 展开；名字行上的点击**不**触发展开（仍用于选中/改名） |
| 单击展开视图的空白处 / `Esc` | 收起（逐瓦片缩回卡片） |
| 滚轮 / `←` `→` / `PgUp` `PgDn` | 翻页；底部页码点同步高亮 |
| 单击图标 | 启动/打开 |
| 右键图标 | 原生 Shell 菜单 + 本程序项（与卡片内一致） |
| 从资源管理器拖文件进来 | 收进当前大文件夹（`DragOver`/`Drop`） |

> 单击卡片空白处即展开是顺带补上的：此前只有缩略区能展开，空白处单击没有任何反应。

---

## 三、沉浸皮肤（`CardSkin.Immersive`）

### 3.1 为什么必须做成“皮肤”而不是直接改值

卡片是挂在独立 `HwndSource` 上的 `UserControl`，**收不到 `Application.Resources` 的变更通知**，
`DynamicResource` 不会重新求值。所以视觉参数必须走 `CardPalette` 由 App 逐张下发
（这条结论在 v10 已经被“白描边残留”验证过一次）。皮肤因此做成 `CardSkin` 枚举 + `CardPalette.Skin`，
而不是“再塞几个资源键”。

```csharp
public enum CardSkin { Classic = 0, Immersive = 1 }
// AppConfig.Skin，默认 Immersive；ConfigService.Normalize 做 Enum.IsDefined 校验
```

### 3.2 视觉差异（`ThemeService.ApplyCardResources`）

| 项 | 经典（Classic） | 沉浸（Immersive） |
|---|---|---|
| 圆角 | `BaseCornerRadius ≈ 44.24` | **`ImmersiveCornerRadius = 60`**（仍受 `shortSide × 0.45` 收敛） |
| 白主题底色 | `0xD9 FFFFFF → 0xCC EEF1F6` | `0xE8 FFFFFF → 0xDC F1F4F9`（更实、渐变差更小） |
| 黑主题底色 | `0xD9 2A2D33 → 0xCC 17191D` | `0xE4 2E3138 → 0xD4 181A1F` |
| 描边 | `0x1A000000` / `0x1CFFFFFF` | **完全透明 `0x00000000`** |
| 悬停色 | 白 `0x1F` / 黑 `0x26` | 白 `0x24` / 黑 `0x2C`（更明显一点） |

沉浸皮肤去掉了描边——参考视频里那块容器**没有轮廓线**，边缘定义交给投影与渐变的明暗差。
圆角从 44 提到 60 是为了接近视频里“胶囊感”的大圆角；`Math.Min(60, shortSide * 0.45)` 保证
1×2 这种窄卡片不会变成“两头半圆”。

`CardMetrics.Calculate` 因此新增可选参数 `skin`（默认 `Classic`，保持旧自测与旧调用点行为不变）：

```csharp
double skinRadius = skin == CardSkin.Immersive ? ImmersiveCornerRadius : BaseCornerRadius;
double radius = Math.Min(skinRadius, shortSide * 0.45);
```

### 3.3 切换入口

托盘右键 → **卡片皮肤** → 「沉浸（参考视频）」/「经典」。切换后：
`ThemeService.SetSkin` → 重算调色板 → 逐张卡片 `ApplyTheme(palette)` → `ApplyBounds()`（圆角变了要重排）
→ 防抖写 `config.json`。日志会记 `skin=`，便于排查“为什么没生效”。

---

## 四、展开视图内拖动排序

### 4.1 手势与判定

按住某个瓦片拖动超过系统阈值（`SystemParameters.MinimumHorizontalDragDistance`）即进入拖动：

1. 瓦片跟随鼠标（`_offset` 平移），并放大到 1.06 + 提高不透明度（“拿起来了”）；
2. 落点所在格显示**圆角高亮框**（强调色描边 + 15% 填充），跟手实时移动；
3. 松手：`DropTargetIndex` 算出目标索引 → `Items.Move(from, to)` → `NotifyItemsChanged()`
   → `OrderChanged` → App 防抖写 `config.json`；
4. 拖到窗口外松手 = 沿用“取出”语义（移回桌面并从大文件夹移除），与卡片内拖动排序一致；
5. `Esc` / 拖回原位 / 落点在网格外：`AnimateSnapBack` 原地弹回，不改顺序。

面板本身要能区分“点在图标上”和“点在空白处（收起）”，所以瓦片的
`MouseLeftButtonDown` 一律 `Handled = true`；只有真正落到 `RootLayer` 上的点击才算“点空白”。

### 4.2 重排的“滑动”而不是“闪一下”

重排后如果直接重建页面，视觉上会瞬间跳变。落盘顺序改完后：

```csharp
CaptureTileCenters();            // 记录每块瓦片的旧中心
BuildPage(_page);                // 按新顺序重建
ApplySlideFrom(oldCenters);      // 新瓦片从“旧位置”平移到自己的新位置，180ms
```

于是看到的是“其它图标让位滑开、被拖的图标插进去”，与参考视频里图标重排的观感一致。

### 4.3 顺序的权威来源仍是 `folder.Items`

拖动改的是 `FolderItem` 列表本身，不是仅改 UI 顺序：
`NotifyItemsChanged()` 之后卡片的 B1 显示规则、缩略区内容、下次展开的页序都跟着变。
锁定所有大文件夹时 `ExpandedTile.CanDrag = false`，拖动直接不启动。

---

## 五、验证与产物

### 5.1 构建与自测

- `dotnet publish -c Release -r win-x64`（自包含单文件）：**0 错误 0 警告**。
- `--selftest`：**99 PASS / 0 FAIL**。删除了 v10 那批已被新视图取代的面板动效断言，
  新增 v11 一批（布局与皮肤 24 项，见 `docs/test-report.md` 第 10 节）：
  1920→6 列 / 超宽屏→8 列 / 窄屏→3 列、网格宽度占内容区 55%–80%、
  12 条只占 2 行且一页放得下、自动分页、空目录 1 页、
  首格左上与末格右下、网格不越出内容区、`SlotFromPoint` 与 `SlotCenter` 互相自洽、
  网格外返回 −1、第二页落点含页首偏移、越界钳制、
  `StartScale ≤ 1` 且有下限、飞入起点等于卡片格中心、溢出条目从卡片中心出发、
  沉浸圆角等于 60 且与行列无关、比经典更大。

### 5.2 实机端到端

数据目录 `build\temp\v17-data`（独立于用户真实配置），一块 3×3 卡片「工作区」含 12 个引用条目，
卡片放在桌面左下角空白处（`X=120, Y=940`）：

```
12:04:09 [INFO] 展开：工作区（12 项）
12:04:09 [INFO] 展开视图：窗口=(0,0) 3440×1392 dpi=1 画布=3248×1100 网格=8×2 单元=280×347
12:04:26 [INFO] 展开视图：点击空白处收起。
12:04:26 [INFO] 展开视图：收起请求（可见=True, 动画中=False）。
12:04:28 [INFO] 展开：工作区（12 项）
```

- **全屏沉浸**：3440×1392 截图确认整屏模糊壁纸、居中标题「工作区」、8 列网格（12 项 2 行）、
  每个图标带名字、无窗口边框与标题栏（`docs/screenshots/v11-expanded-immersive.png`）。
- **单击空白处收起 → 再次单击卡片重新展开**：上面三条日志闭环。
- **展开视图内拖动排序**：注入真实鼠标拖动 `(742,530) → (1300,530)`，`config.json` 由
  `[01-报告, 02-预算, 03-周会, …]` 变为 `[02-预算, 03-周会, 01-报告, …]`，
  日志 `展开视图排序：01-报告.txt 由第 1 位移到第 3 位。`；
  截图里的高亮框与重排后的顺序一致（`docs/screenshots/v11-expand-reorder.png`）。
- **沉浸皮肤**：2 倍放大截图确认大圆角、无描边、半透明磨砂表面、名字在卡片下方
  （`docs/screenshots/v11-skin-immersive-card.png`）。

### 5.3 产物

| 文件 | 大小 | SHA-256 |
|---|---|---|
| `dist/publish/DesktopBigFolder.exe` | 68.4 MiB | `67578fafeab944dec2605f4d268c4abf381ea95f8ca3ed7bed1e34fc04dc1868` |
| `dist/DesktopBigFolder-Setup-1.7.0.exe` | 63.1 MiB | `1ae54993d649757b2cc1b58a955c51817f880765e84f8bdb9d59c5b99426d353` |

### 5.4 本轮截图（`docs/screenshots/`）

| 文件 | 内容 |
|---|---|
| `v11-expanded-immersive.png` | 3440×1392 全屏展开：模糊壁纸 + 居中标题 + 8 列网格（12 项 2 行） |
| `v11-expand-reorder.png` | 拖动排序中：`02-预算 / 03-周会 / 01-报告(高亮落点) / 04-设计稿` |
| `v11-skin-immersive-card.png` | 沉浸皮肤卡片（3×3，2 倍放大）：大圆角、无描边、磨砂半透明、名字在下方 |
| `v11-desktop-immersive.png` | 桌面全景：沉浸皮肤的 3×3 卡片「工作区」与普通桌面图标并存 |

---

## 六、取舍与仍需人工确认

1. **列数 3–8 而不是照搬视频的 3 列**。手机竖屏 3 列是屏幕宽度的约束，不是设计意图；
   桌面照搬会让图标排成一条竖线。代价：超宽屏一页能放 40 个（8×5），与视频的“一屏少量图标”观感不同。
2. **背景是壁纸模糊，不是实时毛玻璃**。未调用未公开的窗口模糊 API（沿用既有约束）；
   壁纸被换成动态壁纸（如 Wallpaper Engine）时，取到的静态图可能与眼前不符——此时观感会不一致。
3. **翻页是离散的**，没有做参考视频里那种“滑动惯性”。滚轮/方向键/页码点都能翻，
   但触控板横向滑动的惯性未实现。
4. **单页时不显示页码点**（与视频一致的做法），多页时才出现。
5. 动画中间帧仍无法在无交互会话中截取：飞入时间轴、逐个延迟的手感，
   以及“拖动排序时其它图标让位”的观感，建议在真实交互会话里再确认一次。
