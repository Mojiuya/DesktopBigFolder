# 测试记录（1.1.0 / v3）

## 1. 环境

| 项 | 值 |
|---|---|
| 操作系统 | Windows 11（10.0.26300），x64 |
| 屏幕 | 3440×1440 |
| .NET SDK | 8.0.428（工作区便携 SDK） |
| 运行时 | Microsoft.WindowsDesktop.App 8.0.34 |
| 安装器 | Inno Setup 6.0.5 (u) |
| 应用 | 1.1.0，win-x64，自包含单文件 |
| 测试账号 | 当前用户（管理员账户，但安装器 UAC 后主程序仍 asInvoker/Medium） |

> Windows 10 22H2 未实机回归；结论仅对上述环境成立。安全/提权/卸载结论建议由具备资质的 Windows 平台或软件安全人员最终复核。

## 2. 构建与自测

命令：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\package.ps1 -SkipBuild
```

结果：`SELFTEST_RESULT=PASS`；单文件 71,727,036 字节（68.4 MiB）。

自测覆盖：

- B1：3×3 M=0/8/9/10/12/13；1×2 M=1/2/3；2×1 M=3；6×6 M=36/40；全部 R×C 组合与 M 边界抽样；
- C4：缩略 ≤ 大图标 45%、2×2 不越格、圆角 12%–18%、6×6 在 1366×768 不溢出；
- F2：上限 30pt、31→30、8→9、30pt→40DIP、30pt 名字行增高；
- N1：右边缘吸附、Alt 关闭、拖出工作区钳制；
- N2/N3：默认白色主题、默认开启阴影；
- F3：文件夹引用加入；A3 文件哈希不变；
- 路径安全：拒绝 http/UNC/shell；1×1 拒绝。

最终产物 SHA-256（以 `dist\*.sha256` 为准）：

```text
DesktopBigFolder.exe:
ab5c7fe96b97b90a30f9172503f127239f5fdb7615bfce77ac9f512d7342f7b8

DesktopBigFolder-Setup-1.1.0.exe:
78e5e361fd5bdae89e43c520cb3f5c6e863ad8fd690c52b4874b160d79b148a4
```

> 最终安装包 63.0 MiB；以上为最终实测哈希，另见 `dist\*.sha256`。

## 3. 安装（UAC/提权/原用户上下文）

测试路径：`C:\Temp\db3`（静默等价命令，安装器仍以管理员模式运行）。

结果：

```text
安装器日志：User privileges: Administrative；Install mode root key: HKEY_LOCAL_MACHINE
开始菜单：C:\ProgramData\Microsoft\Windows\Start Menu\Programs\大文件夹\大文件夹.lnk
桌面：C:\Users\Public\Desktop\大文件夹.lnk
HKLM 菜单：HKLM\Software\Classes\DesktopBackground\Shell\DesktopBigFolder
  MUIVerb=新建大文件夹
  command="C:\Temp\db3\DesktopBigFolder.exe" --new-folder-at-cursor
HKCU Run：C:\Temp\db3\DesktopBigFolder.exe --autostart（runasoriginaluser）
主程序完整性 RID=8192（Medium）
```

N5 取消场景：

```text
/MERGETASKS=!desktopicon,!startup
desktop=False
run=
startMenu=True
```

最终包复测（`C:\Temp\db5`）：

```text
Run="C:\Temp\db5\DesktopBigFolder.exe" --autostart
config StartWithWindows=True, Folders=0
安装日志 Parameters: --register-startup=1
光标 (1200,700) → Folders[0].X=1036, Y=518.8
卸载后 install/hkMenu/desktop/startMenu/run/data 均为 False，进程数 0
```

对最终 SHA-256 包再做一次 `C:\Temp\db6` 冒烟：

```text
安装 exit=0；app/hkMenu/desktop/startMenu=True；Run=--autostart
卸载 exit=0；install/hkMenu/data=False；进程数=0
```

## 4. F4 新建位置与单实例 IPC

应用运行后，将光标置于 (1200,700)，执行 `--new-folder-at-cursor`：

```text
config Folders[0].X=1036, Y=518.8
日志：原生拖放目标已注册；卡片窗口创建；已创建新的大文件夹
```

窗口中心对齐光标（X=1200−窗口宽/2，Y=700−窗口高/2），证明命令没有丢失光标位置，且 IPC/首次启动两条路径均生效。

## 5. 卸载（运行中/无残留）

卸载命令：`unins000.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART`。

结果：

```text
installDir=False
hkMenu=False
desktopLnk=False
startMenu=False
run=
data=False
processes=0
卸载日志：Removed all? Yes
```

清理项：程序目录、HKLM 右键菜单、公共开始菜单/桌面快捷方式、原用户 HKCU Run、卸载注册表项、`%LOCALAPPDATA%\DesktopBigFolder`。

> 卸载器遍历已加载 `HKEY_USERS`，以覆盖“安装器提权后当前 HKCU 是管理员账户”的场景；未在真实“标准用户 + 管理员凭据”双账户机器上回归。

## 6. 视觉/交互验证

- 白色主题 + 13pt + 12 个真实快捷方式：`docs/screenshots/c4-card-1.1.0.png`；8 大 + 右下 2×2 缩略 4 个。
- 黑色主题 + 30pt + 12 个真实快捷方式：`docs/screenshots/theme-black-30pt-crop.png`；白字黑阴影 + 1px 描边，名字行增高，未压住卡片。
- 阴影：开启时截图中卡片外缘可见柔和阴影；关闭时 `docs/screenshots/shadow-off.png` 无外扩阴影。代码使用独立 `WS_EX_TRANSPARENT` 窗口，关闭时 Dispose。
- 原生拖放：启动日志出现“原生拖放目标已注册：hwnd=...”。
- 主题/阴影托盘菜单、N1 手工拖动、F3 从 Explorer 实拖：本机自动化环境无法可靠向交互桌面注入鼠标，未做端到端录屏；已用配置/资源/算法/注册日志验证代码路径。

## 7. 未完成/受限项

| 项 | 原因 | 建议 |
|---|---|---|
| Windows 10 22H2 实机 | 无 Win10 环境 | 目标机跑安装/卸载/托盘/多屏回归 |
| 标准用户 + 管理员凭据双账户 | 当前以管理员账户测试 | 在标准用户机器验证 UAC/原用户 HKCU/快捷方式 |
| F3 实拖、N1 手工拖动 | 无法可靠注入交互桌面鼠标 | 在目标机补录屏；检查原生注册日志 |
| 托盘菜单手工点击 | 同上 | 手工切换黑/白、阴影、30pt，确认即时生效 |
| 长时内存/GDI soak | 缺少可靠输入注入 | PerfView/任务管理器监控句柄与私有字节 |
| 代码签名 | 无证书 | 正式发布前签名并校验 SmartScreen |
| 安全复核 | 需求明确要求具备资质人员 | 提交 Windows 平台/软件安全复核 |

## 8. 复现步骤

```powershell
# 构建
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\package.ps1 -SkipBuild

# 自测
.\dist\publish\DesktopBigFolder.exe --selftest
Get-Content .\selftest.log

# 安装（测试路径）
.\dist\DesktopBigFolder-Setup-1.1.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=C:\Temp\db3 /LOG=C:\Temp\db3-install.log

# 取消桌面图标/开机启动
.\dist\DesktopBigFolder-Setup-1.1.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=C:\Temp\db4 /MERGETASKS=!desktopicon,!startup /LOG=C:\Temp\db4-install.log

# 卸载
C:\Temp\db3\unins000.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=C:\Temp\db3-uninstall.log
```

---

## 9. v1.6.0 本轮实测（2026-11-14）

环境：Windows 11，单显示器，便携 SDK `tools/dotnet8`，Inno Setup 6.0.5（`tools/InnoSetup6`）。
会话为**无交互桌面会话**（截图/像素采样可用，键盘与动画中间帧不可用）。

### 9.1 构建与自测

| 项 | 结果 |
|---|---|
| `dotnet build -c Release`（win-x64 自包含单文件） | 0 错误 0 警告；`dist/publish/DesktopBigFolder.exe` 68.4 MiB |
| `--selftest` | **88 PASS / 0 FAIL**（新增 19 项：圆角 3、互斥 7、排序落点 4、展开动效 5） |
| 发布包 SHA-256 | `93f71255c7878f6c74d14b17e19703e5e0e6fcfece4ed717b9aa9212c08b0f3c` |
| 安装包 | `dist/DesktopBigFolder-Setup-1.6.0.exe` 63.1 MiB，SHA-256 `622667c309f9dd272ad14f0723d156a6bb6fcad5b5949f6a4ad018629a32225d` |

> 环境注意：本机的“移到回收站”操作会**先删除再报错**（`Some operations were aborted`），
> `build.ps1`/`package.ps1` 的安全删除因此会以退出码非 0 中断。已用“先手动清理
> `dist/publish`、`build/selftest-data`、`selftest.log` 再运行”的方式绕过，产物本身正常。

### 9.2 拖动排序（需求 2）实机端到端

数据目录 `build/temp\drag-data`（独立于用户真实配置），两张 2×2 卡片：`排序测试`(60,60) 含
`甲/乙/丙` 三个引用、`互斥测试`(560,60) 空卡片。

1. 启动后放大截图确认卡片内 甲(左上) / 乙(右上) / 丙(左下)；
2. `mouse_event` 注入真实拖动：(120,120) → (120,222)，即把「甲」拖到「丙」所在格；
3. 2 秒后读 `config.json`：

```
排序测试 ['乙.txt', '丙.txt', '甲.txt']      # 原为 ['甲.txt','乙.txt','丙.txt']
```

4. 截图复核：卡片重绘后标签变为 乙(左上) / 丙(右上) / 甲(左下)，与配置一致。

### 9.3 卡片互斥（需求 3）实机端到端

1. 从空白格 (224,224) 起手把 `排序测试` 拖到 (600,224)，名义位置 `X=436`，与其邻居
   (`X=560`, 宽 228) 重叠 104px；
2. 松手后 `config.json` 中 `排序测试 X=332`——正好 `560 − 228`，两卡片窗口**相切无交集**；
3. 截图复核：两张卡片并排、无重叠。

### 9.4 阴影与描边（需求 5）

| 采样点（白主题 3×3） | 阴影开 | 阴影关 |
|---|---|---|
| 卡片上边缘外侧（y=40） | 84.76 | 111.12 |
| 远处壁纸（y=10） | 40.65 | 44.33 |

→ 差异只出现在紧贴卡片的外沿，说明投影落在卡片外而不是被画成轮廓；
4 倍放大（`docs/screenshots/v10-shadow-*-corner4x.png`）看不到那条 2px 黑线，白/黑主题均无可见描边。

### 9.5 展开动效（需求 4）

`--expand` 启动后截图：面板左上角与 3×3 卡片左上角重合（约 `(66,66)`），面板完全覆盖卡片。
动画中间帧无法在无交互会话中截取，数值正确性由 5 项自测保证（起点矩形 == 卡片矩形）。

### 9.6 未完成/受限

1. 动画观感、拖动排序手感需真实交互会话确认；
2. 多显示器 + 混合 DPI 的互斥未实测（当前用物理像素窗口矩形）；
3. 托盘菜单点击（阴影开关/主题）本轮未逐项手工点击，代码路径与像素采样已覆盖。

## 10. v1.7.0 本轮实测（2026-11-15）

环境同第 9 节（Windows 11、单显示器 **3440×1392**、便携 SDK + Inno Setup 6.0.5、无交互桌面会话）。
参考素材：`VID_20261115_113454.mp4`（582×1280、2.72s、30fps），用 `ffmpeg` 抽 27 帧到
`build/temp/vidref/f001..f027.jpg` 逐帧比对。

### 10.1 构建与自测

| 项 | 结果 |
|---|---|
| `dotnet publish -c Release -r win-x64`（自包含单文件） | 0 错误 0 警告；`dist/publish/DesktopBigFolder.exe` 68.4 MiB |
| `--selftest` | **99 PASS / 0 FAIL**（新增 v11 布局/皮肤断言 24 项，删除 v10 中 13 条已被取代的面板动效断言） |
| 发布包 SHA-256 | `67578fafeab944dec2605f4d268c4abf381ea95f8ca3ed7bed1e34fc04dc1868` |
| 安装包 | `dist/DesktopBigFolder-Setup-1.7.0.exe` 63.1 MiB，SHA-256 `1ae54993d649757b2cc1b58a955c51817f880765e84f8bdb9d59c5b99426d353` |

> 环境注意（与 9.1 同）：本机“移到回收站”会**先删除再报错**（`Some operations were aborted`），
> `build.ps1`/`package.ps1` 的安全删除因此会以非 0 退出中断在这一步。本次的处理：
> 发布与安装包编译本身成功；自测步骤改为按脚本同样的步骤手工执行（同一 `--selftest` 参数、
> 同一数据目录、同一可写 `TMP/TEMP`），结果 `SELFTEST_RESULT=PASS`。
> 另一个坑：脱离 `build.ps1` 直接启动单文件包时若 `%TEMP%` 不可写，进程会以 `0x800080A0` 静默退出、
> 不写任何日志——需要设置 `TMP/TEMP` 或 `DOTNET_BUNDLE_EXTRACT_BASE_DIR`。

### 10.2 全屏沉浸展开（需求 1）

数据目录 `build\temp\v17-data`：一块 3×3 卡片「工作区」含 12 个引用条目（`01-报告.txt` … `12-摘要.txt`），
卡片置于桌面左下角空白处 `X=120, Y=940`。启动后单击卡片：

```
12:04:09 [INFO] 展开：工作区（12 项）
12:04:09 [INFO] 展开视图：窗口=(0,0) 3440×1392 dpi=1 画布=3248×1100 网格=8×2 单元=280×347
```

- 窗口 `(0,0) 3440×1392` = 铺满整屏，无边框/标题栏；
- 画布 `3248×1100` = 屏宽减去两侧各 96 的留白、屏高减去标题行与页脚行；
- 网格 `8×2`、单元 `280×347`、图标 168：12 条正好两行居中，**不是**按“可容纳 3 行”排上去。

截图为 `docs/screenshots/v11-expanded-immersive.png`：整屏模糊壁纸 + 居中标题「工作区」+ 8 列网格
（12 项两行）+ 每个图标带名字 + 无窗口边框。单页时页码点按设计隐藏。

**收起/重开闭环**（点空白处收起 → 再单击卡片）：

```
12:04:26 [INFO] 展开视图：点击空白处收起。
12:04:26 [INFO] 展开视图：收起请求（可见=True, 动画中=False）。
12:04:28 [INFO] 展开：工作区（12 项）
12:04:28 [INFO] 展开视图：窗口=(0,0) 3440×1392 dpi=1 画布=3248×1100 网格=8×2 单元=280×347
```

### 10.3 展开视图内拖动排序（需求 3）

用 `mouse_event(MOVE|ABSOLUTE)` + `LEFTDOWN/LEFTUP` 注入真实拖动，把第一格「01-报告.txt」
拖到第三格位置：`(742,530) → (1300,530)`。

1. 拖动中截图（`docs/screenshots/v11-expand-reorder.png`）：第三格显示高亮落点框，
   第一格空出，顺序已是 `02-预算 / 03-周会 / 01-报告(高亮) / 04-设计稿`；
2. 松手后日志：

```
[INFO] 展开视图排序：01-报告.txt 由第 1 位移到第 3 位。
```

3. `config.json` 复核：

```
原：['01-报告.txt', '02-预算.txt', '03-周会.txt', '04-设计稿.txt', ...]
后：['02-预算.txt', '03-周会.txt', '01-报告.txt', '04-设计稿.txt', ...]
```

→ 顺序写回的是 `folder.Items` 本身，卡片重绘后的 B1 显示同步变化。

### 10.4 沉浸皮肤（需求 2）

2 倍放大截图（`docs/screenshots/v11-skin-immersive-card.png`）确认：

- 圆角明显大于经典皮肤（60 DIP vs 44.24），3×3 卡片呈“胶囊感”；
- **看不到描边线**（描边资源为 `0x00000000`）；
- 表面是更实的磨砂半透明（白主题 `0xE8→0xDC`），壁纸仍可透出；
- 名字在卡片**下方**、白色带投影。

自测同时断言：沉浸 3×3 圆角 == `ImmersiveCornerRadius(60)`、与行列组合无关、且大于经典。

### 10.5 未完成/受限

1. **动画中间帧**仍无法截取（无交互会话），飞入时间轴与逐个延迟的手感需真实会话确认；
2. **翻页多页场景**未在实机走一遍（3440 屏 8×2=16/页，12 条只有一页），
   分页与“第二页落点含页首偏移”由自测覆盖；
3. 托盘的「卡片皮肤」子菜单本轮**未手工点击**：切换路径（`SetSkin` → 调色板下发 → `ApplyBounds` → 写盘）
   由代码与 `skin=` 日志覆盖，皮肤本身的视觉已通过直接以沉浸值启动验证；
4. 多显示器：展开视图固定铺满**主显示器**工作区，未做“按卡片所在屏取工作区”。

## 11. v1.8.0（v12）验证记录

### 11.1 自动化

| 项 | 命令 | 结果 |
|---|---|---|
| 构建 | `dotnet build -c Release` | 0 错误 0 警告；`FileVersion 1.8.0.0` |
| 自测（目录版） | `DesktopBigFolder.exe --selftest` | **115 PASS / 0 FAIL**，`SELFTEST_RESULT=PASS` |
| 自测（单文件） | `dist\publish\DesktopBigFolder.exe --selftest` | **115 PASS / 0 FAIL** |

v12 新增 16 条断言：

- 高斯模糊：半径 0 逐像素恒等（`SequenceEqual`）、均匀色块模糊后仍均匀（无边缘暗边）、
  单点模糊后中心变暗且邻点被点亮、总亮度守恒（±15%）、半径越大影响窗口越大；
- 圆角：缩放 0 = 直角、0.5 = 标准圆角一半、不影响卡片尺寸、非法值退回标准圆角；
- 模糊半径钳制 0–30；
- 布局矩阵（5 分辨率 × 4 缩放 = 20 组合）：网格不越界、单元宽 180–300、图标 104–190、
  列数 ≥3 且至少一页、缩放越大列数越少、图标物理尺寸不缩小。

### 11.2 实机（3440×1440 @100%，数据目录 `build/temp/v17-data`）

启动日志：

```
主题已应用：dark=False, cardTheme=White, skin=Immersive, accent=#CE4933
动画帧率：显示器刷新率 60Hz，按 60fps 采样动画。
展开视图：窗口=(0,0) 3440×1440 dpi=1（显示器=1） 画布=3248×1100 网格=8×2 单元=280×347 模糊=16dip 任务栏=模糊 帧率=60Hz
大文件夹已启动（托盘模式，elevated=False）。
```

- **模糊 0**：背景与任务栏均清晰（`v12-blur-0.png`）——证明半径 0 是恒等，不是“弱模糊”；
- **模糊 16**：壁纸细节糊成柔和色块（`v12-blur-16.png`）；
- **模糊 30**：叶子纹理完全不可辨（`v12-blur-30.png`）；
- **任务栏**：`v12-taskbar-blur.png` 是 1200×90 的 1:1 裁切，图标已糊成彩色斑块、文字不可读；
- **圆角 0**：卡片四角为直角（`v12-corner-0.png`），尺寸与图标布局不变；
- **右键菜单**（`v12-context-menu-shift.png`）：`Shift + 右键` 打开经典扩展菜单，
  **首项即「新建大文件夹」**（带本程序图标），其后才是 查看 / 排序方式 / 刷新 / …；
- **新式菜单**（`v12-context-menu-modern.png`）：右键 → 新建 子菜单共 10 项，
  **未收录**「新建大文件夹」（验证了 `ShellNew` 路线在 build 26300 上不可用）。

### 11.3 命令行开关

| 命令 | 结果 |
|---|---|
| `--classic-menu`（=status） | 日志 `经典右键菜单当前：开`，退出码 0 |
| `--classic-menu=on` / `=off` | 写/删 `HKCU\Software\Classes\CLSID\{86ca1aa0-…}\InprocServer32`，日志与注册表读回一致 |
| `--classic-menu=on` 后重启资源管理器 | 菜单**仍是新式**（build 26300 不再响应此开关）|

### 11.4 未完成/受限

1. **托盘菜单里的两个滑块未手工点过**：本机自动化会话 `Shell_NotifyIcon(NIM_ADD)` 返回
   `ERROR_ACCESS_DENIED(5)`（`elevated=False`、与 Explorer 同会话、任务栏窗口存在），
   即该会话的通知区域拒绝注册。滑块逻辑由配置写入 + 启动日志（`模糊=16dip 任务栏=模糊`）
   + 自测断言覆盖；**需在目标机点一次确认 UI**。
2. **144Hz/165Hz 的帧率自适应**未实测（本机 60Hz），代码路径与日志已确认。
3. **多显示器混合 DPI** 未实测（本机单屏 3440×1440 @100%）；由布局矩阵与 `DisplayGeometry`
   的按屏取值覆盖，混合 DPI 下的卡片坐标偏移已在 README 列为已知限制。
4. **任务栏模糊的动态内容**（时钟跳分、通知弹出）不会实时更新，属设计取舍。

## 12. v1.8.1（v12.1）验证记录

### 12.1 自测（`--selftest`）

```
SELFTEST_RESULT=PASS     124 PASS / 0 FAIL
```

v12.1 新增 9 条（全部为纯函数，无需 UI）：

| 断言 | 结果 |
|---|---|
| 合成分辨率 = 物理宽一半（1920@100% → 960×540） | 960×540 |
| 合成分辨率上限 1280（3840×2160@150%） | 1280×720 |
| 合成分辨率下限 480（800×600 小屏） | 480×360 |
| 合成画面与屏幕同比例 | ✔ |
| 底部任务栏映射为 48 DIP 高（100%） | `0,1032,1920,48` |
| 150% 缩放下任务栏位置/高度一致 | `0,1032,1920,48` |
| 不贴边的矩形不当作任务栏 | `Empty` |
| 另一块屏的任务栏被排除 | `Empty` |
| v5 旧配置升级后任务栏回到“保持清晰” / v6 不覆盖用户选择 | ✔ / ✔ |

### 12.2 实机（3440×1440 @100%，Windows 11 build 26300）

打开同一个大文件夹（10 项），在两种“连任务栏一起模糊”设置下各抓一张整屏 + 一张 1:1 边界裁切：

| 设置 | 截图 | 观察 |
|---|---|---|
| 不勾选（默认） | `docs/screenshots/v12.1-backdrop-taskbar-clear.png`、`v12.1-boundary-clear.png` | 桌面为一整片连续模糊；底部任务栏**图标清晰可辨**（微信/QQ/WorkBuddy 等），与展开前一致；两者交界处是任务栏自身的上边缘，**不再有“两段模糊”的接缝** |
| 勾选 | `docs/screenshots/v12.1-backdrop-taskbar-blur.png`、`v12.1-boundary-blur.png` | 任务栏化成柔和色块，颜色从桌面平滑过渡到任务栏区域，**没有硬边**；与 1.8.0 的同档截图（`v12-taskbar-blur.png`）对比，原先那条横贯屏幕的硬边消失 |

对照 1.8.0 的同一位置 1:1 裁切（`v12-taskbar-blur.png`）：上下两段亮度/色彩密度不同、边界处像素值有阶跃；
1.8.1 的 `v12.1-boundary-blur.png` 在边界附近为连续梯度（模糊核跨越边界取样），阶跃消失。

### 12.3 配置迁移实测

`config.json` 原为 `SchemaVersion 5` + `BlurTaskbar: true`（1.8.0 的默认值，不是用户显式选择）。
换 1.8.1 启动并展开后：任务栏呈现为**清晰**（截图 `v12.1-backdrop-taskbar-clear.png`），
说明迁移 `incoming < 6 → BlurTaskbar = false` 生效；把同一份文件的 `SchemaVersion` 手工改成 6 再启动，
任务栏则是**一并模糊**（`v12.1-backdrop-taskbar-blur.png`），说明新配置不会被迁移覆盖。
其余字段（10 个条目、模糊半径 20、圆角 0.287）在两种情况下都保持原值。

### 12.4 未完成/受限

1. 本机自动化会话以 Git Bash 启动的进程**写不了 `%LOCALAPPDATA%`**（日志与配置均落不下来，
   但读取正常），因此本轮行为证据以**截图 + 自测**为准；日志断言改由自测与配置读回覆盖。
2. 多显示器**混合 DPI** 下的任务栏叠加未实测（本机单屏）。逻辑上由 `TaskbarRectDip` 的
   “必须贴本屏边”校验兜底：判不出来就不叠加，不会错位。
3. 托盘菜单项「连任务栏一起模糊」未手工点击（本机托盘注册被拒，见第 11.4 节），
   由配置写入 + 重启截图验证两种状态。

## 13. v1.9.0（v13）验证记录

### 13.1 自测（`--selftest`）

```
SELFTEST_RESULT=PASS     172 PASS / 0 FAIL
```

本轮新增 12 条（相对 v1.8.1 的 160 条）：

| 断言 | 结果 |
|---|---|
| 主题共四种 / 旧值 0、1 仍是浅色、深色 | ✔ |
| 主题枚举无皮肤残留（无 `White`/`Black` 名字） | ✔ |
| 亮度：纯白=1、纯黑=0 | ✔ |
| 混色 50% 黑≈中灰；比例 >1 被钳制 | ✔ |
| 主题越界回落浅色；`Wallpaper` 不被迁移篡改 | ✔ |
| 旧配置 `"Black"` → 深色、`"White"` → 浅色、条目未丢 | ✔ |
| 新配置写 `"Dark"`，不再写 `"Black"` | ✔ |
| 卡片模糊 0/30/NaN 钳制、配置层同样钳制 | ✔ |
| `NormalizedViewbox` 中心卡片 = 0.25,0.25,0.5,0.5 | ✔ |
| 越界取样夹到 0–1；屏外卡片退回整图 | ✔ |
| 遮罩 5 种形状几何铺满 48×48 且已冻结 | ✔ |
| 5 种形状画到 `Path` 上真的出像素（居中填充、角点透明） | ✔ |
| 圆形四角为空；圆角方形四角被填满；叶形右下接近直角 | ✔ |
| 遮罩按尺寸缓存（同实例）；越界值回落“无” | ✔ |
| 自绘滑块：已选段为填充色、未选段保持灰轨、两侧颜色明显不同 | ✔ |

### 13.2 实机（3440×1440 @100%，Windows 11 build 26300）

| 项目 | 截图 | 观察 |
|---|---|---|
| 卡片背景磨砂 + 超椭圆遮罩 | `docs/screenshots/v13-card-blur-squircle.png` | 卡片内能看到壁纸被模糊后的色块；图标边缘圆润、彼此形状一致；卡片圆角干净、无直角溢出 |
| 圆形遮罩 | `docs/screenshots/v13-card-mask-circle.png` | 原本是方形图标的 .NET / ISCC 等全部变成正圆，说明 `OpacityMask` 生效 |
| 展开视图 | `docs/screenshots/v13-expanded-panel.png` | 整屏一次模糊、无横向硬边；标题、网格、页码点齐全；任务栏以展开前截图叠回、保持清晰 |
| 托盘菜单 | `docs/screenshots/v13-tray-menu.png` | 标题「大文件夹 1.9.0」；32px 行高、4px 圆角高亮、子菜单箭头；「图标形状」一行 5 个形状，选中的圆形用强调色；两个滑块都有强调色已选段 + 白色圆钮 |

### 13.3 本轮遇到的问题与结论（供后续排查参考）

1. **菜单弹窗里 `DynamicResource` 不可靠**：滑块模板里的 `{DynamicResource SliderFillBrush}`
   在弹出层中解析不到，表现是“已选段填充消失”。最终改为自绘控件 + 代码直接赋画刷。
2. **DWM 强调色自带 alpha**（`ColorizationColor` 常见 `0xC4`）：半透明强调色叠在浅色菜单上
   淡成灰，看起来仍像“没有填充”。`AccentBrush()` 里强制不透明并做亮度/饱和度兜底。
3. **枚举改名会让整份配置作废**：主题从 `White/Black` 改名 `Light/Dark` 后，旧的字符串值
   反序列化失败会走“配置损坏 → 回退默认”，用户的 10 个条目会一起丢。用专用转换器兼容旧名。
4. **卡片“看不见”不等于没渲染**：`PrintWindow` 能抓到完整内容而屏幕为空，属于分层窗口像素
   未推送；本机复现时其实是自动化脚本先把窗口最小化（`WM_SIZE 160×28`）导致。
   排查顺序建议：`GetWindowRect` → `PrintWindow` → 屏幕截图，三者对齐后再下结论。
5. **`--menu` 调试入口**：托盘图标在自动化会话里注册会被拒（`Shell_NotifyIcon` 失败），
   新增 `--menu` 直接在鼠标位置弹菜单，既方便截图验证，也给这类机器留了设置入口。

### 13.4 未完成/受限

1. 本机自动化会话无法点击 UAC，**安装包的 UAC 弹窗与安装流程仍需在目标机手工确认**；
   已通过读取 PE 清单确认 `requireAdministrator` 写入成功、文件长度未变（安装数据完好）。
2. 托盘图标注册在本会话被系统拒绝，菜单是通过 `--menu` 渲染验证的；
   “右键托盘图标”这一步需在真机手点一次。
3. 144Hz/165Hz 下的帧率手感未实测（本机 60Hz）；`DetectMaxRefreshRate` 的逻辑有日志可核对
   （会打印“当前 60Hz / 面板最高 XHz → 按 Xfps 采样”）。
