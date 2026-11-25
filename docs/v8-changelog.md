# v8 变更记录（1.4.1）：托盘菜单闪现导致无法退出

## 1. 用户报告

> 右键托盘图标菜单只出现一下就消失了，导致我没法使用菜单，现在无法退出程序，修复他

现象：右键托盘图标，菜单出现后约一百毫秒内自动消失，任何菜单项都来不及点。
后果：唯一的图形化退出入口失效，用户只能去任务管理器结束进程。

## 2. 根因

1.4.0 为了修「点了菜单项没反应」，把 `OnMenuWatchdogTick` 里“是否关闭菜单”的前台判定
改成了**「前台窗口不是本进程 → 立刻关闭菜单」**：

```csharp
// 1.4.0（错误）
var foreground = NativeMethods.GetForegroundWindow();
if (foreground != IntPtr.Zero && !IsOwnWindow(foreground) &&
    !IsMenuWindowOrOwnedPopup(foreground))
{
    CloseMenu();   // ← 第一个 tick 就会命中
    return;
}
```

这条判定在托盘场景下**必然成立**，原因有两个，缺一不可：

- WPF 的 `ContextMenu` 弹出层是 `WS_EX_NOACTIVATE` 窗口，`IsOpen = true` 时**不会成为前台窗口**；
- 从托盘图标右键弹出时，前台窗口是**任务栏（explorer.exe）**，属于其它进程。

于是看门狗定时器（120ms 周期）的第一个 tick 就满足 `!IsOwnWindow(foreground)`，
菜单在约 120ms 后被 `CloseMenu()` 收掉——肉眼看到的就是“闪一下”。

第二个放大因素：`_ignoreMouseUntil`（打开后 250ms 的忽略期）判断**排在**前台判定之后，
所以这个保护期对前台这条路径完全无效。

## 3. 修复

### 3.1 前台判定改为“基线比较”（核心）

新增字段 `_foregroundAtOpen`，在真正弹出菜单的那一刻记录前台窗口，
之后只判断**“相对这个基线有没有换到另一个程序”**：

| 当前前台 | 1.4.0 行为 | 1.4.1 行为 |
|---|---|---|
| 与打开时相同（任务栏） | 关闭 ❌ | 保持 ✅ |
| 同一进程的另一个窗口（任务栏 → 桌面） | 关闭 ❌ | 保持 ✅ |
| 本进程窗口（菜单/子菜单/卡片/对话框） | 保持 ✅ | 保持 ✅ |
| 另一个程序的窗口 | 关闭 ✅ | 关闭 ✅ |
| 句柄为 0 或取不到进程信息 | 关闭 ❌ | 保持（保守）✅ |

判定逻辑抽成纯函数 `Services/TrayForegroundPolicy.cs`，不再散落在 P/Invoke 里，
因此可以被自测直接覆盖（见第 4 节）。

### 3.2 忽略期前置并延长到 400ms

`DateTime.UtcNow < _ignoreMouseUntil` 的检查移到前台判定**之前**。
右键抬起后的按键残留状态、Explorer 正在把前台从任务栏切到桌面，都属于“用户还没开始操作”。

### 3.3 菜单弹出延后到下一轮消息循环

`ShowMenu()` 不再在托盘窗口的 `WndProc` 里同步 `IsOpen = true`，而是
`Dispatcher.BeginInvoke(OpenMenuNow, DispatcherPriority.Normal)`。原因：

- 托盘图标的 `WM_RBUTTONUP` 由 Explorer 派发，此刻 Explorer 可能仍持有鼠标捕获，
  紧随其后的鼠标消息会让弹出层立刻自动关闭；
- 前台窗口也可能正在切换，导致“切走了”误判。

延后一轮可以同时躲开这两件事，是托盘菜单的常规做法。

### 3.4 拿不到菜单句柄时不误关

`_menuHwnd` 为 0 时无法可靠区分“点在菜单里”和“点在菜单外”，这种情况**不再关闭菜单**，
交给 WPF 自身的 `StaysOpen = false` 处理。

## 4. 验证

### 4.1 自测（`--selftest`）

新增 6 项针对本次回归的断言，全部通过（总计 **58/58 PASS**）：

```
PASS  托盘菜单 前台仍是打开时的任务栏不关闭
PASS  托盘菜单 任务栏切到桌面不关闭
PASS  托盘菜单 前台切到本进程窗口不关闭
PASS  托盘菜单 前台取不到进程时不关闭
PASS  托盘菜单 前台为 0 时不关闭
PASS  托盘菜单 前台切到其它程序才关闭
```

第一条正是 1.4.0 的失败点：旧逻辑在该条件下返回“需要关闭”，新逻辑返回“保持”。

### 4.2 端到端（真实桌面会话）

本机存在真实的 explorer 进程（`Progman` / `Shell_TrayWnd`，pid 10996），
把 `Progman` 设为前台（**外部进程**，与用户右键托盘时的状态一致），
再用 `PostMessage(WM_TRAYICON, WM_RBUTTONUP)` 打开托盘菜单：

```
foreground before post = pid=10996 class=Progman title='Program Manager'
== posted WM_TRAYICON / WM_RBUTTONUP (foreground=explorer) ==
t=0ms    menuWindows=0
t=300ms  menuWindows=1
...
t=3000ms menuWindows=1
menu alive up to 3000ms
RESULT-1: PASS (menu survived 3s with foreground=explorer)
```

随后用 UI Automation 在菜单里点「退出」：

```
menu item count = 13
exit item found, enabled=True
invoked 退出
RESULT-2: PASS (process exited in 100ms, no residual process)
```

日志对应：

```
[INFO] 托盘命令：退出
[INFO] 开始退出流程。
[INFO] 已从保管库还原：DeepSeek Harness.lnk
[INFO] 退出前已从保管库还原 1 个条目到桌面。
[INFO] 退出清理完成，正在结束进程。
```

> 说明：退出时把保管库文件移回桌面、配置里保留 `Storage=Vault` 标记，是既有设计
> （下次启动由 `Reconcile` 重新收纳），不是本次改动引入的行为。

## 5. 改动文件

| 文件 | 改动 |
|---|---|
| `src/DesktopBigFolder/Services/TrayIconService.cs` | 新增 `_foregroundAtOpen`；`ShowMenu` 拆成 `ShowMenu` + `OpenMenuNow`；重写 `OnMenuWatchdogTick`；新增 `HasSwitchedToAnotherProgram` / `GetWindowProcessId`；忽略期 250→400ms 并前置 |
| `src/DesktopBigFolder/Services/TrayForegroundPolicy.cs` | **新增**，前台切换判定纯函数 |
| `src/DesktopBigFolder/Services/SelfTestRunner.cs` | 新增 6 项断言 |
| `src/DesktopBigFolder/DesktopBigFolder.csproj`、`installer/DesktopBigFolder.iss` | 版本 1.4.0 → 1.4.1 |
| `README.md` | 1.4.1 说明、安装包名、文档清单 |

## 6. 应急退出方式（本版本已不需要，保留说明）

若菜单仍因环境原因不可用，可直接结束进程：

```powershell
& "C:\Program Files\DesktopBigFolder\DesktopBigFolder.exe" --shutdown
```

该命令会请求优雅退出（还原保管库、清理托盘、保存配置），最多等 12 秒，仍在才强杀；
退出码 0 表示已完全退出，2 表示需要强制结束。
