# 1.3.0 变更记录（进程清理、拖出健壮性、菜单与动效）

本版本基于 1.2.0 增量修复，不改变 B1 显示规则、C4 视觉骨架与 A3 收纳安全边界。
所有新增/修改代码均带简体中文注释，改动限定在相关文件与函数内。

---

## 一、问题与根因

### 1. 退出/卸载后进程残留，重装被要求“先终止进程”

**三条独立成因叠加**：

| # | 位置 | 问题 |
|---|---|---|
| 1 | `App.xaml.cs` `--shutdown` 分支 | 发出 IPC 后**立即 `Shutdown(0)`**，不等旧实例真正结束。安装器只等待“本进程”退出，于是旧进程仍存活时就开始覆盖文件 |
| 2 | `installer/DesktopBigFolder.iss` | 只在 `InitializeSetup` 里**弹框提示**用户自己关进程，从未真正结束；`CloseApplications=yes` 依赖 Restart Manager，托盘程序常不响应 `WM_CLOSE` |
| 3 | 同上 `CurUninstallStepChanged` | `usUninstall` 阶段先 `ReclaimVault` 再删目录，但此时进程可能还在运行、占着保管库文件 → `RenameFile` 失败 → 文件随后被 `DelTree` 删除 |

**修复**：

- 新增 `ProcessShutdown`（`Services/SingleInstanceService.cs`）：
  - `WaitForOthers(timeout, forceKill)` 轮询同名进程（排除自身 PID），超时才
    `CloseMainWindow` → `Kill(entireProcessTree)`；
  - `IpcClient.SendAndWaitAck` 增加应答等待，`WriteLine` 成功不再视为命令已执行。
- `--shutdown` 改为：快速路径（无其它实例直接退出）→ 发 IPC 并等应答 → **等待旧实例消失（最多 12 秒）**
  → 退出码 0/2 反映是否清理干净。
- `--restore-vault` 开头先确保没有实例存活（最多 6 秒，超时强杀），再动保管库。
- 安装器新增 `IsAppRunning` / `StopDesktopBigFolder` / `PrepareToInstall`：
  复制文件前先 `--shutdown` → 轮询 10 秒 → 仍残留则 `taskkill /F /T /IM DesktopBigFolder.exe`；
  彻底失败则中止安装并给出可操作提示。
- 卸载顺序改为 **停进程 → `CleanupAllUserHives`（内含 ReclaimVault）→ 删数据目录**；
  停不掉就 `Abort`，宁可卸载失败也不删用户文件。
- 移除 `usUninstall` 中对 `{localappdata}` / `GetEnv('USERPROFILE')` 的直接清理：
  提权上下文里它们可能指向管理员账户，会把握管库文件错移到管理员桌面。
  原用户的还原与清理统一由 `CleanupAllUserHives` 按 `ProfileList` 的 SID 处理。
- `[UninstallRun]` 增加 `--restore-vault` 作为二次兜底。

### 2. 双击安装包未弹 UAC

**实测结论（不是配置问题）**：用两个最小安装包（`PrivilegesRequired=admin` 与 `=lowest`）编译对比，
生成的 `Setup.exe` **manifest 字节一致，均为 `asInvoker`**。可见 Inno Setup 6.0.5 不使用 manifest 提权。

进一步查 `tools/InnoSetup6/app/Setup.e32`：可检出 `runas` 字符串与
`ShellExecuteEx` / `GetTokenInformation` / `OpenProcessToken` / `AllocateAndInitializeSid` 导入，
且**没有** `IsUserAnAdmin`（该 API 在 UAC 下会误判）。即提权由安装引擎在运行时正确发起。

因此 `PrivilegesRequired=admin` 已是对该版本 Inno 的正确配置，本版本**未改动提权方式**，
只补了两件事：

- 安装前主动结束旧进程（消除“文件被占用 → 报权限不足”的误判路径）；
- README 记录实测结论与兜底方式（右键“以管理员身份运行”）。

### 3. 连续快速拖出报 `UnauthorizedAccessException`

**根因有两层**：

1. **并发**：连续拖出会让多个 `TryRestore` 几乎同时进入，在**同一桌面目录**里各自
   `BuildUniquePath` 后立即 `File.Move`，形成“同名目标”竞争；
2. **目标目录不可写**：条目原始位置可能是 `C:\Users\Public\Desktop`（公共桌面），
   普通权限无法写入，`File.Move` 直接抛 `UnauthorizedAccessException`；
   另外杀软/云同步刚扫过源文件时句柄未释放，也会瞬时失败。

**修复**（`Services/VaultService.cs`）：

- 新增 `SemaphoreSlim _gate`，`TryStore` / `TryRestore` 统一串行化（同卷重命名是微秒级，用户无感）；
- 新增 `TryMoveWithRetry`：
  - 每轮重新计算不冲突目标名（消除 TOCTOU 撞名）；
  - **权限类错误**（`UnauthorizedAccessException` 或 `IOException` + `HResult 0x80070005`）
    改投用户桌面根目录，并写日志；
  - 其它错误 80/160/240ms 退避重试，最多 4 次；
  - 最终失败时给出可读原因（“目标目录不可写：…”/“文件正被其他程序占用…”）并记录 `HResult`；
- 新增 `TryMovePathDiagnostic` 保留原始异常类型，供上述分支判断。

### 4. 托盘菜单文案与“刷新引用索引”

- “名字大小”→“**大文件夹命名大小**”，“名字字体”→“**大文件夹命名字体**”，
  与“显示图标名字”区分开，避免误解为卡片内图标文字。
- 删除“刷新引用索引”：该动作已由 `ReferenceWatcherService` 的文件变更监听自动执行
  （`OnReferencesMayChanged` 走同一套 `RemoveInvalidAll` + 刷新流程），手动入口只是重复扫描。
  卡片右键菜单里针对单个大文件夹的“刷新引用”保留。

### 5. 展开面板缺动效

`Views/ExpandedPanelWindow.xaml` 给 `PanelBorder` 加 `ScaleTransform`（`RenderTransformOrigin=0.5,0.5`），
`.xaml.cs` 新增 `PlayOpenAnimation`：

- 打开：先置 92% + 全透明再 `Show()`（避免先画一帧全尺寸再缩回的闪烁），
  190ms `CubicEase(EaseOut)` 缩放到 100%，同时 150ms 淡入；
- 收起：130ms 缩到 96% + 淡出，动画结束才 `Hide()`；
- `_closing` 标志避免“收起动画未结束又被重新打开”时被回调误隐藏。

### 6. 拖动改行列只有松手才变化

**原实现**：`OnResizeGripMove` 只更新中间的 `R×C` 提示，松手才 `ResizeCommitted`。

**新实现**：

- `BigFolderCard.PreviewResize(rows, cols, originX, originY)`：
  - 按新行列重算 `CardMetrics` 与 `GridLayoutResult`，写入 `_previewLayout`；
  - `BuildGrid` 改用 `_previewLayout ?? _folder.Layout`，因此**不写模型**就能实时重排；
  - `CaptureTileCenters` 在换度量前记录每个条目的旧中心点，重建后对新 tile 施加
    `TranslateTransform(delta)` 并 160ms 缓动回 0 —— 图标从旧格子“滑”到新格子；
  - 同一档位重复调用直接忽略，避免每帧重建。
- `BigFolderWindow` 订阅 `LayoutPreviewed` / `LayoutPreviewEnded`，
  `ApplyBounds` 在预览期间使用临时 `_previewMetrics` / `_previewX` / `_previewY`，
  窗口与阴影同步跟随，卡片变大不会被客户区裁掉。
- `OnResizeGripDown` 锚定 `_resizeStartCellSize` 与 `_resizeStartMetrics`：
  预览会不断改写 `_metrics`，档位推导必须以起始步长为基准，否则越拖越飘。
- `OnResizeGripUp` 直接采用预览算出的行列（不再二次推导），提交后由 `Rebuild` 回到模型状态。

---

## 二、改动文件清单

| 文件 | 改动 |
|---|---|
| `src/DesktopBigFolder/Services/SingleInstanceService.cs` | 新增 `ProcessShutdown`；`IpcClient.SendAndWaitAck` |
| `src/DesktopBigFolder/App.xaml.cs` | `--shutdown` 等待+强杀；`--restore-vault` 前置检查；移除 `RefreshRequested` 订阅 |
| `src/DesktopBigFolder/Services/VaultService.cs` | 串行闸门、`TryMoveWithRetry`、权限回退、诊断日志 |
| `src/DesktopBigFolder/Services/TrayIconService.cs` | 菜单文案；移除“刷新引用索引”及事件 |
| `src/DesktopBigFolder/Views/ExpandedPanelWindow.xaml(.cs)` | 缩放 + 淡入淡出动效 |
| `src/DesktopBigFolder/Views/BigFolderCard.xaml.cs` | 预览布局、实时重排、图标滑入动画、锚定起始度量 |
| `src/DesktopBigFolder/Views/BigFolderWindow.cs` | 预览度量驱动窗口/阴影尺寸 |
| `installer/DesktopBigFolder.iss` | `StopDesktopBigFolder` / `PrepareToInstall`；卸载顺序；`--restore-vault` |
| `src/DesktopBigFolder/DesktopBigFolder.csproj` | 版本 1.3.0 |
| `README.md` | 版本、菜单、动效、进程处理、已知限制 |
| `docs/v6-changelog.md` | 本文件 |

---

## 三、验证记录

| 项 | 结果 |
|---|---|
| `dotnet build -c Release -r win-x64` | 通过，0 错误 0 警告 |
| `build.ps1`（发布 + `--selftest`） | PASS，**48 项全绿**，无 FAIL |
| `package.ps1`（ISCC 编译） | 成功；Pascal 脚本（含新增过程）通过编译 |
| 安装包 | `DesktopBigFolder-Setup-1.3.0.exe`，63.1 MiB |

**在最小安装包上做的 manifest 实测**（问题 2 的判断依据）：

```
probe-admin.exe  (PrivilegesRequired=admin)   -> requestedExecutionLevel level="asInvoker"
probe-lowest.exe (PrivilegesRequired=lowest)  -> requestedExecutionLevel level="asInvoker"
```

**无法在本环境验证、需人工确认的三项**（不静默跳过）：

1. 双击安装包是否弹出 UAC（本环境无法点击 UAC，且安装会改动系统）；
2. 连续快速拖出是否不再报错（需要真实桌面与真实拖拽手势）；
3. 展开/收起与拖动重排的视觉观感（本环境无交互桌面会话，
   WPF 在 `HwndSubclass.HookWindowProc` 处就抛 `DllNotFoundException`，无法挂载任何窗口）。

进程清理逻辑同样只能靠代码审查：`--shutdown` 需要启动 WPF 应用，本环境起不来。
建议在目标机用以下命令确认：

```powershell
# 启动后应能在 3 秒内干净退出，且退出码为 0
& "C:\Program Files\DesktopBigFolder\DesktopBigFolder.exe" --shutdown
$LASTEXITCODE
Get-Process DesktopBigFolder -ErrorAction SilentlyContinue
```

---

## 四、安全建议

本版本新增了“主动结束进程”与“卸载前中止保护”两处涉及系统状态的行为，
建议由具备资质的 Windows 平台 / 软件安全人员复核：

- `taskkill /F /T /IM DesktopBigFolder.exe` 按镜像名匹配，会结束所有同名进程（含其他路径的副本）；
- 卸载器在无法停止进程时 `Abort`，属“宁可失败也不删数据”的保守选择，但会中断卸载流程；
- 保管库的还原移动仍是同卷 `File.Move`，跨卷直接拒绝，不产生复制与中途副本。
