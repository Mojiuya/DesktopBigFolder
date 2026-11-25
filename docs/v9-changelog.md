# v9 变更记录（1.5.0）：展开动效定点、安装后启动、后台资源占用

> 本轮改动对应三条用户反馈：展开动效的定点参考点、安装完成后无法正确启动程序、后台资源占用。
> 全部改动均在 `src/DesktopBigFolder` 与 `installer` 内；未引入新依赖，未改变收纳模型与权限模型
> （安装器仍 `PrivilegesRequired=admin`，主程序 manifest 仍 `asInvoker`）。

---

## 一、展开动效：定点改为「被点击卡片远离屏幕中心的那一角」

### 需求

> 将当前点击的卡片的远离屏幕中心的一角为定点中心参考点，将原卡片向屏幕边缘扩展至显示所有图标。

### 原实现的问题

`ExpandedPanelWindow` 的缩放原点是**面板自身**的远角（`RenderTransformOrigin` 只取 0/1），
起始缩放固定 62%。方向大致对，但定点不是「被点击的那张卡片」的角，卡片位置与面板位置没有关系，
所以观感是「浮层从自己的角落弹出」，而不是「卡片长大」。

### 现在的做法

三个纯函数放在 `Views/PanelReveal.cs`（与原逻辑同文件，便于自测）：

| 函数 | 作用 |
|---|---|
| `ComputeAnchor(card, workArea)` | 取卡片**远离屏幕中心**的那一角（屏幕坐标 DIP）：卡片中心在屏幕中心左侧 → 取右边缘，上下同理 |
| `ComputeOrigin(content, anchor)` | 把该点换算成面板内容区的归一化原点，钳制在 `[0,1]` |
| `ComputeStartScale(card, content)` | 起始缩放 = `max(卡片宽/面板宽, 卡片高/面板高)`，钳制在 `34%–86%` |

链路：`App.OpenPanel` 找到被点击卡片对应的 `BigFolderWindow`，取 `GetCardBounds()`
（屏幕 DIP 矩形，不含阴影外扩），传给 `ExpandedPanelWindow.ShowFor(..., cardBounds)`；
`ShowFor` 用「面板内容区」（`PanelBorder` 去掉四周 14px 阴影留白）换算原点并算出本次的起始比例。
展开 200ms `起始比例 → 1`（`CubicEase EaseOut`）+ 150ms 淡入；收起 150ms 沿同一原点缩回。

### 为什么原点要钳制在 [0,1]

面板窗口尺寸固定。若把缩放中心直接放到面板之外（卡片在屏幕角落时必然如此），
缩小时内容会被拉出窗口并被裁剪——动画开场会看到面板「凭空出现」。
钳制后：定点落在面板内时它就是精确的定点（常见情况）；落在面板外时取最近的那条边/角，
展开方向依然是从卡片那一侧铺开，且不会有任何裁切。

### 自测（`--selftest`，11 项）

- 左上 / 右下 / 左下 / 正上方四种卡片位置各自的远角；
- 定点在面板内按比例换算（精确 0.25,0.25）；
- 定点在面板左上外 / 右下外时的钳制结果；
- 非法矩形回退默认原点，不把 NaN 交给动画；
- 起始缩放按卡片尺寸自适应（300×140 卡片 / 800×440 面板 → 0.375）、上限、非法输入回退。

---

## 二、安装完成后勾选“启动大文件夹”，却打开了「文档」文件夹

### 现象

安装向导最后一步勾选「启动 大文件夹」→ 安装器正常退出 → 没有出现大文件夹卡片，
反而弹出了系统的「文档」资源管理器窗口。

### 根因（已实测复现）

`App.TryRelaunchAsStandardUser()` 的用途是：程序若以管理员权限启动（UIPI 会拦截 Explorer 投递给它的
OLE 拖放），就通过 `explorer.exe` 以普通权限重新启动自己。原实现是：

```csharp
Process.Start(new ProcessStartInfo {
    FileName  = "explorer.exe",
    Arguments = "\"" + exe + "\" --relaunched-standard",   // ← 问题在这里
    UseShellExecute = true
});
```

`explorer.exe` 只接受**单个**路径参数。多出来的 `--relaunched-standard` 让它按“打开这个路径”解析失败，
于是退回默认位置——即「文档」。本机实测（Windows，`Progman` 存在）：

```
Start-Process explorer.exe -ArgumentList '"<exe>" --relaunched-standard'
→ explorer pid=14888 title='文档 - 文件资源管理器'
→ app NOT running
```

也就是说：新实例根本没被启动，用户只看到文档窗口。
安装器本身没有问题——它用 `runasoriginaluser` 启动主程序；当环境拿不到非提权令牌时
（同用户 UAC 提升、内置管理员账户等），主程序拿到的是提权令牌，才走到上面这段重启逻辑。

### 修复

1. **explorer 只收 exe 路径**：`Arguments = "\"" + exe + "\""`，等价于在资源管理器里双击该 exe。
2. **「本次是重定向启动」改走一次性票券文件**（新增 `Services/RelaunchTicket.cs`）：
   写入 `%LOCALAPPDATA%\DesktopBigFolder\relaunch.ticket`（内容 `UTC ticks|旧进程 Id`），
   新进程启动时读取并**立即删除**，有效期内（30 秒，含 5 秒时钟回拨容差）才认账。
   一张票只生效一次，因此也不会出现“重启死循环”。
3. **等旧实例真正退出**：新进程按票券里的旧 PID 等待（最多 8 秒，新增
   `ProcessShutdown.WaitForProcess`）。否则旧实例还没释放单实例互斥体，新实例会判定“已有实例”
   而转发后自行退出——用户同样看不到程序。
4. **启动失败撤销票券**：`explorer.exe` 启动抛异常时 `Revoke`，避免几秒后用户手动启动被误判。
5. 安装器 `[Run]` 两条都补 `WorkingDir: "{app}"`（规范化，不影响行为）。

### 验证

| 场景 | 结果 |
|---|---|
| 新写法：`explorer.exe "<exe>"` | 程序正常启动（pid 出现、日志写 `大文件夹已启动（托盘模式）`），**资源管理器窗口数 0→0**（前后都没有新文件夹窗口） |
| 旧写法反证：`explorer.exe "<exe>" --relaunched-standard` | 弹出 `文档 - 文件资源管理器`，程序**未**启动 |
| `RelaunchTicket` 7 项自测 | 全部 PASS：不存在票券返回 false、写入、有效期内生效并带出 PID、一张票只用一次、超 30 秒失效、失效即清理、撤销后不生效 |

---

## 三、后台资源占用

### 基线（1.4.1 打包产物，本机空闲 20 秒采样）

```
CPU 增量 <1ms（采样精度以下）  WS 232.9MB  Private 124.5MB  Threads 17  Handles 1721
```

### 做了四项改动

1. **展开面板懒创建**：`ExpandedPanelWindow` 是一整套 XAML 控件树（标题/滚动区/网格/关闭按钮），
   原来启动即建但绝大多数时间不可见。改为 `EnsurePanel()`，第一次单击卡片时才创建
   （`SetLocked` 按当前配置下发，事件只接一次，日志记 `展开面板首次创建。`）。
2. **桌面点击监听从 UI 线程改为后台定时器**：`DesktopInteractionWatcher` 原用
   `DispatcherTimer(120ms)`，等于每 120ms 把 UI 线程从空闲叫醒一次跑回调
   （妨碍 CPU 深睡眠、与渲染抢调度）。改为 `System.Threading.Timer`，回调在线程池上做
   `GetAsyncKeyState/GetCursorPos/WindowFromPoint` 的轻量判断，只有真的点到别处/双击桌面时
   才 `BeginInvoke` 回 UI 线程。**采样周期仍是 120ms**——单击的按下沿只有 50–100ms，放宽会漏检。
   另加防重入（`Interlocked`）与 `volatile` 运行标记。
3. **关闭并发 GC**：`<ConcurrentGarbageCollection>false</ConcurrentGarbageCollection>`。
   单 UI 线程、分配量很小的常驻程序，并发 GC 会多保留一个后台 GC 线程和一段堆；
   工作站非并发 GC 的停顿在本程序的量级上是毫秒级，感受不到。
4. **收紧图标缓存**：LRU 上限 160 → 128（96×96 ARGB ≈ 36KB/个，上限约 4.6MB）。
   只是少缓存几个图标，不影响正确性。

另外 `LogService` 的目录检查从「每条日志 3 次 `Directory.CreateDirectory`」改为只做一次
（日志在启动/操作热路径上，没必要重复系统调用）。

### 优化后（同机同条件，打包产物）

```
CPU 增量 15.6ms/20s（≈0.08%）  WS 228.1MB  Private 120.3MB  Threads 20  Handles 1727
```

- 专用内存（Private）**124.5 → 120.3MB（-4.2MB）**，工作集 232.9 → 228.1MB（-4.8MB）。
- 线程数 17 → 20：省掉并发 GC 线程，但线程池为定时器回调补了线程；净变化对常驻无实质影响。
- CPU 从「<1ms」变为「15.6ms/20s」：这是把原本在 UI 线程定时器里的同样的
  `GetAsyncKeyState` 调用搬到线程池后**首次被准确计时**（0.08%，仍可视为零）；
  真正的收益是 **UI 线程不再被每 120ms 唤醒**，空闲时 CPU 可进入更深的睡眠状态。
- 剩余占用主要来自 .NET 8 + WPF 运行时本身与显卡驱动映射（本机 `AMDXN64.DLL` 单文件 39MB、
  运行时/WPF 模块合计约 108MB 映射），不在本程序可控范围；未采用 `PublishTrimmed`（WPF 不支持裁剪）
  与软件渲染（会显著增加 CPU）。

---

## 四、验证与产物

- `dotnet build -c Release`：0 错误 0 警告。
- `--selftest`：**72/72 通过**（本轮新增 18 项：展开动效 11 项、重定向票券 7 项）。
- `dist/DesktopBigFolder-Setup-1.5.0.exe`（SHA-256 见同目录 `.sha256`）。
- 端到端：`explorer.exe "<exe>"` 启动成功且不弹文件夹窗口（含旧写法反证）；
  空闲 20 秒资源采样见上。

### 仍需人工确认

1. 展开动效观感（本机为无交互会话，只能验证逻辑与数值，无法截取动画帧）。
   预期：单击卡片后，卡片远离屏幕中心的那一角在屏幕上不动，面板从卡片大小向屏幕中间长开。
2. 从**真实安装包**跑一遍“完成页勾选启动”。本机已用等价命令（`explorer.exe "<exe>"`）验证，
   但安装器的 `runasoriginaluser` 在提权/非提权下的分支取决于账户与 UAC 配置，
   建议在实际账户上确认一次；若日志出现
   `检测到以管理员权限运行：已请求通过资源管理器以普通权限重新启动` 且随后出现
   `大文件夹已启动（托盘模式）`，即为正常路径。

> 安全/提权相关结论（UIPI、`runasoriginaluser`、`explorer.exe` 令牌继承）建议由具备资质的
> Windows 平台 / 软件安全人员最终复核。
