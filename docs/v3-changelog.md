# v3 增量改动、根因与验证记录

> 版本：1.1.0（在 1.0.0 现有工程上增量修改，未重写架构、未更换技术栈）
> 工作目录：`E:\Deepseek Workspace\Desktop folder`
> 安全/提权/卸载兼容性结论建议由具备资质的 Windows 平台或软件安全人员最终复核。

## 1. 五个缺陷的根因分析

| 编号 | 复现步骤 | 根因 | 改动点 | 验证 |
|---|---|---|---|---|
| F1 | 标准用户双击安装包失败，必须右键“以管理员身份运行” | 1.0.0 使用 `PrivilegesRequired=lowest`，安装器的权限模型与目标机写入 Shell/程序目录所需权限不一致；手动提权后又出现 HKCU/`{localappdata}` 指向管理员账户的上下文错位；主程序若被连带提权，会触发 UIPI | `installer/DesktopBigFolder.iss`：`PrivilegesRequired=admin`、`DefaultDirName={autopf}`、`Run` 使用 `runasoriginaluser`；`src/.../app.manifest` 保持 `asInvoker`；`App.xaml.cs` 仅安装器/Shell 注册提权，主程序普通权限 | UAC 静默等价路径安装成功；安装目录 `C:\Temp\db3`/`db4` 可写；主进程完整性 RID=8192（Medium）；卸载干净 |
| F2 | 名字大小最大只能到 20/28pt，无法到 30pt | `BigFolderModel.NameFontSize` 与 `ConfigService` 硬编码 9..28；单卡片菜单与托盘菜单各自写死 `11,13,15,17,20`，两处不一致；WPF FontSize 是 DIP，旧实现把 pt 当 DIP | 新增 `Models/NameStyle.cs`；`AppConfig`/`ConfigService` 上限 30；两处菜单统一使用 `NameStyle.FontSizeChoices`；`CardMetrics` 动态计算名字行高；`BigFolderCard` 统一 pt→DIP | `--selftest`：30pt 上限、31→30、8→9、30pt→40DIP、30pt 行高增加均 PASS；黑/白截图实测 30pt |
| F3 | 桌面 `.lnk`/文件/文件夹拖不进卡片 | 目标机上残留了早期手动提权启动的高完整性实例（完整性 RID=12288）；Explorer 为 Medium，UIPI 直接阻断 OLE 拖放。另 WPF 分层 `HwndSource` 的 `AllowDrop` 在无边框窗口上偶发未收到消息 | 1) `app.manifest`/安装器保证主程序 `asInvoker`；2) 新增 `Native/CardDropTarget.cs`，直接 `RegisterDragDrop` + `CF_HDROP`；3) 卡片 XAML 默认关闭 `AllowDrop`，原生失败才回退；4) 拖入高亮、路径校验复用 `ReferenceService` | 启动日志出现“原生拖放目标已注册”；`--selftest` 覆盖普通文件/文件夹引用；真实 Explorer 拖拽因本机无可靠输入注入未做端到端录屏 |
| F4 | 桌面右键“新建大文件夹”无效，仅托盘可用 | 1) 1.0.0 只写 HKCU；安装器提权后 HKCU 可能是管理员 hive，原用户看不到；2) 命令只有 `--new-folder`，没有光标位置；3) 单实例 IPC 白名单/命令也不携带位置，`CreateFolder` 固定走 `FindFreePosition` | 安装器改写 HKLM `DesktopBackground\Shell\DesktopBigFolder`（所有用户）；命令改为 `--new-folder-at-cursor`；`App.CreateFolderAtCursor` 读光标；`IpcServer` 白名单增加该命令；`ShellIntegrationService` 检测 HKLM 并清理旧 HKCU；`SHChangeNotify` 刷新 Shell | HKLM 项实测存在，command=`--new-folder-at-cursor`；光标 (1200,700) 时新卡片 X=1036/Y=518.8，符合“窗口中心对齐光标”；桌面右键菜单卸载后消失 |
| F5 | 安装后开始菜单找不到 | 1.0.0 依赖 `{group}` 隐式解析；提权/上下文错位时可能落到管理员账户或错误组；缺少显式的公共程序组路径和覆盖安装清理 | `[Icons]` 显式写 `{commonprograms}\大文件夹\大文件夹` 与卸载项；卸载删除；`CleanupLegacyCurrentUser` 清理旧用户组 | 安装日志显示公共开始菜单 LNK 创建成功；卸载日志删除；开始菜单可搜索 |
| N5 | 安装向导没有“是否创建桌面图标” | 1.0.0 无对应 `[Tasks]`/`[Icons]` | 新增 `desktopicon` 任务（默认 checkedonce）；`{commondesktop}\大文件夹`；卸载自动清理；与 F5 共用公共路径策略 | 默认安装创建公共桌面 LNK；`/MERGETASKS=!desktopicon,!startup` 安装不创建桌面 LNK、不写 Run；两种场景卸载均清理 |

## 2. 新增功能实现位置

| 编号 | 实现 |
|---|---|
| N1 移动/吸附 | `BigFolderCard.xaml.cs`（`OnCardMoveDown/Move/MoveUp/EndMoveDrag`、8px 边缘过滤）；`Services/SnapService.cs`（10px 阈值、其他卡片/工作区/96DIP 网格、Alt 关闭、工作区钳制）；`Views/SnapGuideWindow.cs`（鼠标穿透参考线）；`App.xaml.cs`（`SnapFolder`、`OnMoveCommitted`、相对坐标、显示设置变化重算） |
| N2 黑/白主题 | `Models/AppConfig.cs`（`CardTheme`）；`Services/ThemeService.cs`（`SetCardTheme`/`ApplyCardResources`，约 85%/80% 半透明）；`TrayIconService.BuildMenu` 主题子菜单；`App.SetCardTheme` |
| N3 阴影开关 | `Views/CardShadowWindow.cs`（独立 `WS_EX_TRANSPARENT` 阴影窗口，鼠标穿透）；`BigFolderWindow.SetShadowEnabled`；`App.ToggleShadow`；`TrayIconService` 菜单 |
| N4 白字黑阴影 | `BigFolderCard.xaml`（4 个 1px 深色描边层 + 白色 `NameText` + 黑色 `DropShadowEffect`）；`ThemeService` 固定 `NameForegroundBrush`/`NameOutlineBrush` |
| F2 30pt | `Models/NameStyle.cs`；`AppConfig`/`ConfigService`；`App.ShowFolderMenu` 与 `TrayIconService.BuildMenu` 共用 `FontSizeChoices`；`CardMetrics`/`BigFolderCard` 动态行高与 pt→DIP |

## 3. 口径变更覆盖

| 项 | 1.0.0 | 1.1.0 |
|---|---|---|
| 安装权限 | 当前用户、`PrivilegesRequired=lowest` | 安装器 `PrivilegesRequired=admin`，双击触发 UAC；主程序 `asInvoker` |
| 卡片底色 | 跟随系统明暗的半透明浅色 | 全局黑/白主题，托盘切换；保留半透明 |
| 名字字色 | 随明暗/壁纸自适应 | 固定白字 + 黑色阴影 + 1px 深色描边 |
| 字号上限 | 28（菜单实际 20） | 30pt，两处入口同步 |
| 桌面图标 | 无选项、不创建 | N5 可选；默认勾选；公共桌面 |
| 右键菜单 | HKCU + `--new-folder` | HKLM + `--new-folder-at-cursor` |

## 4. ⚠待确认与【默认假设】

| # | 事项 | 本轮实施 |
|---|---|---|
| Q1 | 名字字号下限/步长 | 沿用下限 9pt、步长 1pt，仅上限改 30pt |
| Q2 | 吸附对象/阈值 | 其他卡片边缘 + 工作区边缘 + 96DIP 桌面网格；10px；Alt 关闭 |
| Q3 | 黑/白是否半透明 | 保留，约 70%–85% 不透明度 |
| Q4 | 主题作用域 | 全局，托盘统一控制；不支持单卡片主题 |
| Q5 | 白底白字可读性 | 保持白字黑阴影，另加 1px 深色描边 |
| Q6 | 桌面图标默认值 | 默认勾选，可取消 |
| Q7 | 覆盖安装保留配置 | 保留 `%LOCALAPPDATA%\DesktopBigFolder`；仅重装程序/快捷方式 |
| Q8 | 多显示器/DPI | 保存相对工作区偏移，显示设置变化时回算并钳制；完整副屏摆放未实现 |
| Q9 | 主程序权限 | 已定：`asInvoker`，仅安装器/Shell 注册提权 |

## 5. 改动文件清单（关键位置）

| 文件 | 改动 |
|---|---|
| `src/DesktopBigFolder/Models/NameStyle.cs` | 新增：9–30pt、步长、pt→DIP、统一选项 |
| `src/DesktopBigFolder/Models/AppConfig.cs` | `CardTheme`、`ShowShadow`、SchemaVersion=2、字号 30、相对坐标字段 |
| `src/DesktopBigFolder/Models/CardMetrics.cs` | 按 pt 字号动态名字行高 |
| `src/DesktopBigFolder/Services/ConfigService.cs` | v2 迁移、30pt/主题校验 |
| `src/DesktopBigFolder/Services/ThemeService.cs` | 黑/白主题、卡片专用 Brush、固定白字/黑描边 |
| `src/DesktopBigFolder/Services/TrayIconService.cs` | 主题/阴影菜单、9–30pt 统一选项 |
| `src/DesktopBigFolder/Services/ShellIntegrationService.cs` | HKLM 检测、HKCU 旧项清理、at-cursor、SHChangeNotify |
| `src/DesktopBigFolder/Services/SingleInstanceService.cs` | `new-folder-at-cursor` 白名单 |
| `src/DesktopBigFolder/Services/SnapService.cs` | 新增：吸附纯计算 |
| `src/DesktopBigFolder/Native/CardDropTarget.cs` | 新增：原生 OLE `IDropTarget`/CF_HDROP |
| `src/DesktopBigFolder/Native/NativeMethods.cs` | OLE、SHChangeNotify、窗口/显示器相关 P/Invoke |
| `src/DesktopBigFolder/Views/BigFolderCard.xaml/.cs` | 30pt 渲染、白字描边、N1 移动、原生拖放高亮、8px 热区 |
| `src/DesktopBigFolder/Views/BigFolderWindow.cs` | 原生拖放注册、阴影窗口、节流定位、移动事件 |
| `src/DesktopBigFolder/Views/CardShadowWindow.cs` | 新增：鼠标穿透阴影窗口 |
| `src/DesktopBigFolder/Views/SnapGuideWindow.cs` | 新增：吸附参考线 |
| `src/DesktopBigFolder/App.xaml.cs` | UAC 原用户注册、at-cursor、主题/阴影、Snap、显示变化、OLE 生命周期 |
| `src/DesktopBigFolder/DesktopBigFolder.csproj` | 1.1.0 |
| `src/DesktopBigFolder/app.manifest` | 保持 `asInvoker`（F1 关键） |
| `installer/DesktopBigFolder.iss` | admin、Program Files、公共快捷方式、HKLM、N5、原用户 Run、旧版/多用户清理 |
| `build.ps1`/`package.ps1` | 1.1.0、工作区临时目录、中文说明 ASCII 副本 |
| `README.md`、`docs/*` | 1.1.0 安装/使用/限制/矩阵/测试/根因 |

## 6. 验证摘要

- `--selftest`：`SELFTEST_RESULT=PASS`（B1 全 R×C、C4、F2 30pt、N1 吸附、N2/N3 默认值、路径安全、A3 哈希、F3 文件夹引用）。
- 安装：UAC/管理员模式安装成功；HKLM 右键菜单、公共开始菜单、公共桌面、原用户 HKCU Run 均写入正确位置。
- 主程序完整性：Medium（RID=8192）；早期残留高完整性实例 RID=12288 已清理，避免 UIPI 干扰。
- F4：光标 (1200,700) 新建卡片 X=1036、Y=518.8；单实例 IPC/首次启动均生效。
- 卸载：程序目录、HKLM 菜单、公共开始/桌面快捷方式、HKCU Run、`%LOCALAPPDATA%\DesktopBigFolder` 全部清理，进程数 0。
- N5 取消场景：`/MERGETASKS=!desktopicon,!startup` 不创建桌面 LNK、不写 Run；卸载无残留。
- 视觉：`docs/screenshots/c4-card-1.1.0.png`、`theme-black-30pt-crop.png`。

> 未完成的端到端自动化：从 Explorer 真实鼠标拖拽、托盘菜单手工点击、Win10 实机、长时间内存/GDI soak。原因与替代验证见 `docs/test-report.md`。
