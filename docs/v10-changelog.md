# v10 变更记录（1.6.0）：圆角统一、卡片内拖动排序、卡片互斥、展开动效重做、阴影与描边分离

本轮五项需求全部来自实机使用反馈。前四项是交互能力，第五项是一个长期被误认为
“阴影”的视觉缺陷（实际画出来的是一条描边），根因有三层，下面逐条说明。

---

## 一、不同行列组合的卡片圆角统一（需求 1）

### 原实现的问题

`CardMetrics.Calculate` 用 `Math.Clamp(shortSide * 0.14, 12, 54)` 算圆角：

| 行列 | 短边 (DIP) | 旧圆角 |
|---|---|---|
| 1×2 / 2×1 | 116 | 16.24 |
| 2×2 | 216 | 30.24 |
| 3×3 | 316 | 44.24 |
| 6×6 | 616 | 54（被上限钳住） |

同一块桌面上并排放三种卡片时，圆角弧度肉眼可辨地不一致，6×6 还被上限压成了“方一点”的形状。

### 现在的做法

以 3×3 卡片为基准，把圆角**算成常量**：

```csharp
public const double CornerRadiusRatio = 0.14;
public static readonly double BaseCornerRadius =
    (3 * BaseCell + 2 * PaddingSize) * CornerRadiusRatio;   // 316 × 14% ≈ 44.24 DIP
```

`Calculate` 里唯一保留的变化是安全收敛 `Math.Min(BaseCornerRadius, shortSide * 0.45)`，
只对 1×1 这类极小的卡片生效，避免圆角超过短边一半出现“两头半圆”的退化形状。
2×2 及以上任何行列组合的圆角因此完全相同。

### 自测（`--selftest`，3 项）

- 3×3 圆角等于 `BaseCornerRadius`；
- 2×2 / 1×2 / 6×6 的圆角与 3×3 **完全相同**；
- 圆角不超过短边一半（收敛规则仍生效）。

---

## 二、卡片内图标拖动排序（需求 2）

### 手势

在卡片内**按住某个图标**拖动（超过 4px 阈值）：卡片显示落点高亮（强调色 22% 填充 + 强调色 1px 描边），
松手时若落点在**本卡片窗口内**则重排，仍在卡片外则维持原有“拖出 = 取出”语义。

### 关键缺陷：判断“是否在卡片内”的方法一直是错的

`IconTile.IsInsideOwnWindow` 原来用 `Window.GetWindow(this)` 拿窗口矩形。本项目的卡片**不是 `Window`**，
而是挂在独立 `HwndSource` 上的 `UserControl`，`Window.GetWindow` 恒为 `null`，
于是每次拖动都被判成“拖出卡片”，排序永远不可能生效。

改为按视觉树找宿主句柄，再比物理像素矩形：

```csharp
if (PresentationSource.FromVisual(this) is not HwndSource src) return false;
NativeMethods.GetWindowRect(src.Handle, out var rect);
// 鼠标屏幕坐标 → 该矩形，含 DPI 缩放
```

### 落点 → 目标序号

换算与 B1 显示规则**同源**，集中在 `GridLayout.DropTargetIndex`，不在 UI 里另写一套：

| 落点格类型 | 目标序号 |
|---|---|
| `Large` | 该格显示的条目序号 |
| `ThumbnailGroup` | `VisibleLargeCount`（排到缩略区之前，保证仍是大图标） |
| `Empty` | 格号本身（落在空格即“插到这个位置”） |
| 越界 / 同一格 | −1（不动） |

落点确定后 `Items.Move(from, target)` → `NotifyItemsChanged()` → `OrderChanged` → 防抖写 `config.json`。

### 自测（4 项）

大图标格取编号、缩略区映射到 `VisibleLargeCount`、越界返回 −1、空格按格号。

### 实机验证

见本文末「四、验证与产物」。

---

## 三、卡片之间互斥，不允许重叠（需求 3）

### 规则

`CardOverlapResolver` 是纯函数（无 UI 依赖，已纳入自测）：

- `Overlaps(a, b)`：两个矩形是否有正面积交集（**相切不算重叠**）；
- `Resolve(moving, others, bounds)`：把 `moving` 从与它相交的卡片里推开，
  每次取**位移最小的那个方向**，最多 8 轮；推不动（被多张卡片围死）就返回当前结果，
  不死循环、不抛异常；
- 最后一律钳制在 `bounds`（工作区内缩 16px，与吸附阈值一致）内。

### 拖动时的顺序不能反

```csharp
var snap = SnapProvider(cardRect, disableSnap);          // 1. 先吸附
var candidate = snap ?? 原始位置;                          // 2. 得到候选位置
var placed = PlacementProvider(candidate);                // 3. 再互斥
```

先互斥再吸附会被吸附又拉回邻居身上。**被推开时同一次事件里把参考线置空**，
否则会出现“有对齐线但卡片没贴上去”的错位。

### 解除重叠的所有时机

拖动中实时推挤只是手感，**落盘前必须再解一次**，否则重启/改行列后又叠在一起：

| 时机 | 调用点 |
|---|---|
| 拖动提交 | `OnMoveCommitted` |
| 改行列提交 | `OnResizeCommitted` |
| 新建大文件夹 | `CreateFolder` |
| 启动加载配置后 | `InitializeRuntime`（有变化才写盘） |
| 分辨率 / 显示器变化 | `OnDisplaySettingsChanged`（有变化才 `ApplyBounds` + 保存） |

互斥用**窗口矩形**（含卡片下方名字行）而不是卡片矩形——卡片底边贴在一起时名字会互相压住。

### 自测（7 项）

相邻卡片不算重叠、正面积相交算重叠、被推开后不相交、位移取最小方向、本来不重叠则原位不动、
越界被钳制、多张卡片围困时仍能返回结果。

---

## 四、展开动效：把“定点缩放”换成“起点矩形 → 终点矩形”的插值（需求 4）

### 需求再确认

单击卡片展开时，以**被点击卡片远离屏幕中心的那一角**为定点圆心，在卡片原位置把卡片
向屏幕中间方向扩展至显示所有图标。

### 上一版（1.5.0）为什么还不够

1.5.0 只是把 `RenderTransformOrigin` 从“面板自己的角”改成了“卡片远角换算到面板内的归一化原点”。
它有两个硬约束：

- 原点被**钳制在 [0,1]**：卡片远角经常落在面板之外（面板比卡片大且向屏幕中心铺开），
  钳制后实际缩放中心漂到面板边上，视觉上有“位移”；
- 单点等比缩放**无法让起点恰好等于卡片矩形**：卡片和面板长宽比不同，等比缩放在一个方向上必然偏大或偏小。

### 现在的做法

放弃 `RenderTransformOrigin`，改成显式的 `TransformGroup`：

```xml
<Border.RenderTransform>
    <TransformGroup>
        <ScaleTransform x:Name="PanelScale" ScaleX="1" ScaleY="1" />
        <TranslateTransform x:Name="PanelOffset" X="0" Y="0" />
    </TransformGroup>
</Border.RenderTransform>
```

`PanelReveal` 提供三个纯函数：

| 函数 | 职责 |
|---|---|
| `ComputeAnchor(card, workArea)` | 取卡片上**离屏幕中心最远**的角（左上/右上/左下/右下） |
| `ComputePanelRect(card, workArea, desiredSize)` | 把面板的**同一只角**钉在该点上，尺寸钳到工作区内并向屏幕中心铺开，保证覆盖被点击卡片 |
| `ComputeStartTransform(card, content)` | `ScaleX = card.Width / content.Width`、`ScaleY = card.Height / content.Height`（各自钳在 0.12–1.0），`Offset = card.Left - content.Left` |

于是动画的起点**精确等于卡片矩形**（宽高各自的缩放比不同，所以不是等比，这正是需求要的“从卡片长出来”）；
终点是恒等变换。220ms 内 `ScaleX/ScaleY/X/Y` 同时插值 + 160ms 淡入；收起时 150ms 沿同一路径缩回卡片原位并淡出。

`content` 取面板去掉 `PanelBorder.Margin`(14) 后的内矩形；起点矩形用
`Rect.Intersect(cardBounds, panelRect)`，交集为空时退回 `cardBounds`，避免面板部分移出屏幕时算出一个畸形起点。

### 自测（5 项）

远角取法（左上卡片→左上角、右下卡片→右下角、左下卡片→左下角、正上方卡片→上边中点一侧）、
`ComputePanelRect` 锚定同一只角且**必须完全覆盖被点击卡片**、尺寸收敛到工作区内、
`ComputeStartTransform` 的起点精确等于卡片矩形、起点缩放不超过 100%、
非法/空矩形退化为恒等变换。

---

## 五、阴影选项被画成了描边（需求 5）

### 现象

- 打开“文件夹阴影”时，卡片四周出现一条**清晰锐利的深色轮廓**，看起来像描边而不是投影；
- 黑色主题下，**已存在**的大文件夹有一圈白色描边，**新建**的却没有；
- 用户无法判断“阴影到底开没开”。

### 根因（三层，全部实测复现）

**根因 1：投影源本身是一个 2px 边框。**
`CardShadowWindow` 的投影源原来是一个 `Background=Transparent` + `BorderThickness=2` 的 `Border`。
`DropShadowEffect` 会把整个视觉（包括那条不透明边框）一起画出来，于是屏幕上真实存在一条 2px 黑线——
这就是“看起来像描边”的直接来源。

**根因 2：阴影窗口的留白小于模糊半径。**
窗口 `Padding=16`，而模糊半径 24：模糊在窗口边缘被裁掉，投影外沿成了**硬边**，进一步强化“描边感”。

**根因 3：半透明卡片允许纯黑从底下透上来。**
卡片不透明度只有 70%–85%，投影若在卡片底下也画，会把卡片本体压暗、颜色发灰。

**根因 4（白描边的来源）：旧卡片没有走新的调色板下发路径。**
`UpdateSelectionVisual` 原来用 `Resources["CardBorderBrush"]` 查找，而卡片在独立 `HwndSource` 中
收不到资源变更通知，于是**已存在的卡片保留着上一套（0x58 白）描边**；新建卡片走 `ApplyTheme` 拿到新值，
所以“旧的有一圈白的、新的没有”。

### 修复

`CardShadowWindow` 重写：

- `Padding = 36`（> 模糊半径 24），模糊不再被窗口裁切；
- 投影源改为**实心黑色圆角 `Border`**（`_blob`），删掉那条被直接画出来的 2px 边框；
- `_root.OpacityMask` 用 `DrawingBrush` + `GeometryGroup(FillRule.EvenOdd)`：整窗矩形**减去**卡片圆角矩形，
  在卡片正下方挖一个洞 → 投影只作用在卡片外沿，半透明卡片不再被压暗；
  尺寸/圆角没变就复用（缓存在 `_maskWidth/_maskHeight/_maskRadius`）；
- `BlurRadius = 24`、`ShadowOpacity = 0.52`。

描边（真正的那条 1px 边，用来压住半透明卡片的边缘）同时降到几乎不可见：

```csharp
Color border = white ? Color.FromArgb(0x1A, 0x00, 0x00, 0x00)   // 原 0x48
                     : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF);  // 原 0x58
```

`UpdateSelectionVisual` 改为**优先取 `_palette?.Border`**，只有在没有调色板（首帧/自测）时才回退到资源查找，
旧卡片不再残留上一套描边。

### 验证

- 离屏渲染对比图（同一卡片，左：旧实现，右：新实现）确认了两条旧画法的问题：
  2px 黑环被直接画出、投影外沿被窗口切成硬边；新实现外沿柔和、卡片本体不被压暗。
- 实机像素采样（白主题，3×3 卡片，同一点位）：
  开启阴影时上边缘外侧亮度 **84.76**，关闭时 **111.12**；远处壁纸 40.65 / 44.33。
  → 阴影只作用在卡片外沿，开关有效且可对比。
- 实机 4 倍放大：白主题、黑主题下均**看不到**描边线；黑主题关闭阴影后与开启阴影的卡片边缘一致，
  确认“阴影”与“描边”已经解耦。

---

## 六、验证与产物

- `dotnet build -c Release`：**0 错误 0 警告**。
- `--selftest`：**88/88 通过**（本轮新增 19 项：圆角统一 3、互斥 7、排序落点 4、展开动效 5，
  并为新语义删除了已失效的旧断言）。
- 实机端到端（独立数据目录 `build\temp\drag-data`，两张 2×2 卡片）：
  - **拖动排序**：把「甲」拖到「丙」所在格后，`config.json` 中顺序由 `[甲,乙,丙]` 变为 `[乙,丙,甲]`，
    卡片重绘后标签位置同步（乙左上 / 丙右上 / 甲左下）。
  - **互斥**：把左卡片拖到 `X=436`（与 `X=560` 的邻居重叠 104px），松手后自动回到 **`X=332`**
    （= 560 − 228，两卡片窗口恰好相切、无交集）。
- 产物：
  - `dist/publish/DesktopBigFolder.exe` 68.4 MiB，SHA-256 `93f71255c7878f6c74d14b17e19703e5e0e6fcfece4ed717b9aa9212c08b0f3c`；
  - `dist/DesktopBigFolder-Setup-1.6.0.exe` 63.1 MiB，SHA-256 `622667c309f9dd272ad14f0723d156a6bb6fcad5b5949f6a4ad018629a32225d`
    （同目录 `.sha256`）。

### 本轮截图（`docs/screenshots/`）

| 文件 | 内容 |
|---|---|
| `v10-reorder-before.png` | 拖动前：2×2 卡片内 甲(左上) / 乙(右上) / 丙(左下) |
| `v10-reorder-after-mutex.png` | 拖动后：排序变为 乙(左上) / 丙(右上) / 甲(左下)，且两张卡片并排相切、无重叠 |
| `v10-shadow-on-corner4x.png` | 白主题、阴影开：卡片圆角处 4 倍放大，外沿柔和、卡片本体不被压暗、看不到描边线 |
| `v10-shadow-off-corner4x.png` | 同一点位、阴影关：外沿只有壁纸本身 |
| `v10-dark-theme-no-border.png` | 黑主题：卡片边缘无白色描边 |
| `v10-expand-anchor.png` | 单击展开：面板左上角与 3×3 卡片左上角重合（约 66,66）并完全覆盖卡片 |

### 仍需人工确认

1. 展开动效观感：本机为无交互会话，只能验证数值（起点矩形精确等于卡片矩形）与静态截图，
   无法截取动画中间帧。建议在真实会话上确认“从卡片原位置向屏幕中间长开”的主观感受。
2. 拖动排序的手感（落点高亮是否够明显、是否需要“拖到边缘自动滚动”）需要真实鼠标操作确认。
3. 多显示器 + 混合 DPI 下互斥使用的窗口矩形是否与视觉一致，建议在双屏环境再确认一次。
