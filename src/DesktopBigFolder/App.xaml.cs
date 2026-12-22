// 文件：src\DesktopBigFolder\App.xaml.cs
// 说明：DesktopBigFolder 源码文件；具体职责、边界条件与安全约束见文件内类/方法中文注释。

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using DesktopBigFolder.Controls;
using DesktopBigFolder.Models;
using DesktopBigFolder.Native;
using DesktopBigFolder.Services;
using DesktopBigFolder.Views;
using Microsoft.Win32;

namespace DesktopBigFolder;

/// <summary>
/// 应用入口与生命周期协调器。
///
/// 单进程、无后台服务：托盘图标 + 每张卡片一个无边框顶层工具窗口 + 一个按需展开的 WPF 浮层。
/// 配置/引用校验/文件监听/启动器均为独立服务，UI 只负责显示与交互。
/// </summary>
public partial class App : Application
{
    private readonly List<BigFolderWindow> _windows = new();
    private SingleInstanceService? _singleInstance;
    private IpcServer? _ipc;
    private ConfigService? _configService;
    private AppConfig _config = new();
    private ReferenceService? _references;
    private ShellIconService? _icons;
    private ThemeService? _theme;
    private ShellIntegrationService? _shellIntegration;
    private StartupService? _startup;
    private ReferenceWatcherService? _watcher;
    private LaunchService? _launch;
    private TrayIconService? _tray;
    private DesktopInteractionWatcher? _interaction;
    private DesktopIconService? _desktopIcons;
    private VaultService? _vault;
    private ExpandedPanelWindow? _panel;
    private SnapGuideWindow? _snapGuides;
    private WallpaperWatcher? _wallpaper;
    private DispatcherTimer? _saveTimer;
    private DispatcherTimer? _trimTimer;
    private DispatcherTimer? _panelRecycleTimer;

    /// <summary>
    /// v1.18.0：实时动态背景模糊的抓帧服务。惰性创建——绝大多数时间用户用的是
    /// 纯色或静态模糊，没有必要为它常驻一个后台线程。
    /// </summary>
    private LiveBlurService? _liveBlur;

    /// <summary>v1.18.0：待处理的抓取目标刷新（同一帧内多次卡片位移只重建一次）。</summary>
    private bool _liveTargetsPending;

    /// <summary>
    /// v1.17.0：模糊滑块拖动时的去抖。整屏模糊是一条“解码/合成 → 高斯 → 上屏”的重链路，
    /// 每滑过一个整数档位都重算会让滑块发滞；这里只在停手 90ms 后重建一次。
    /// </summary>
    private DispatcherTimer? _blurApplyTimer;
    private string _executablePath = string.Empty;
    private bool _cardsVisible = true;
    private bool _exiting;
    private bool _oleInitialized;
    private bool _displayChangeSubscribed;
    private string[] _startupArgs = Array.Empty<string>();

    private Rect WorkArea
    {
        get
        {
            var area = SystemParameters.WorkArea;
            if (area.Width < 200 || area.Height < 200)
                return new Rect(0, 0, 1366, 728);
            return area;
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _startupArgs = e.Args ?? Array.Empty<string>();

        // 兜底异常日志：不把第三方/UI 异常静默吞掉，也不弹主窗口。
        DispatcherUnhandledException += (_, args) =>
        {
            LogService.Error("UI 线程未处理异常。", args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            LogService.Error("AppDomain 未处理异常。", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogService.Error("未观察的任务异常。", args.Exception);
            args.SetObserved();
        };

        try
        {
            // 安装器以管理员身份运行，但本入口通过 runasoriginaluser 以原登录用户执行，
            // 因此这里写的是原用户的 HKCU Run，而不是管理员账户的 Run。
            var startupArg = _startupArgs.FirstOrDefault(a =>
                a.StartsWith("--register-startup=", StringComparison.OrdinalIgnoreCase));
            if (startupArg is not null)
            {
                bool enable = !startupArg.EndsWith("=0", StringComparison.Ordinal);
                var exePath = ShellIntegrationService.CurrentExecutablePath;
                new StartupService().SetEnabled(enable, exePath);
                // 同步配置里的开机启动意图，避免“Run 已删除但托盘仍显示开启”。
                try
                {
                    var configService = new ConfigService();
                    var cfg = configService.Load();
                    cfg.StartWithWindows = enable;
                    configService.Save(cfg);
                }
                catch (Exception ex)
                {
                    LogService.Warn($"同步开机启动配置失败：{ex.GetType().Name}");
                }
                // 安装器已写 HKLM Shell 项；这里由原用户进程通知 Shell 刷新并清理旧 HKCU 项。
                new ShellIntegrationService(exePath).Register();
                Shutdown(0);
                return;
            }

            // v1.14.0：离屏渲染液态玻璃预览（--glass-preview=<目录>）。
            // 不创建窗口、不读配置、不启动托盘，只把玻璃配方合成成 PNG 就退出，
            // 用于视觉比对与回归，也不打断正在运行的实例。
            var glassArg = _startupArgs.FirstOrDefault(a =>
                a.StartsWith("--glass-preview=", StringComparison.OrdinalIgnoreCase));
            if (glassArg is not null)
            {
                try
                {
                    var dir = glassArg["--glass-preview=".Length..].Trim('"');
                    var previewTheme = new ThemeService();
                    previewTheme.Apply();
                    GlassPreviewRenderer.Render(dir, previewTheme);
                    previewTheme.Dispose();
                    Shutdown(0);
                }
                catch (Exception ex)
                {
                    LogService.Error("玻璃预览渲染失败。", ex);
                    Shutdown(1);
                }
                return;
            }

            // v1.16.2：悬停内存基准（--hover-bench[=<log>]）。dev 诊断：屏幕外建一张卡片，
            // 分三组切高亮 / 开关提示 / 混跑，逐轮记录内存与句柄。不创建可见窗口。
            var benchArg = _startupArgs.FirstOrDefault(a =>
                a.Equals("--hover-bench", StringComparison.OrdinalIgnoreCase) ||
                a.StartsWith("--hover-bench=", StringComparison.OrdinalIgnoreCase));
            if (benchArg is not null)
            {
                var benchLog = benchArg.StartsWith("--hover-bench=", StringComparison.OrdinalIgnoreCase)
                    ? benchArg["--hover-bench=".Length..].Trim('"')
                    : Path.Combine(AppPaths.Root, "hover-bench.log");
                int benchCode = HoverBench.Run(benchLog);
                Shutdown(benchCode);
                return;
            }

            // v1.16.1：缩略区瓦片对比图（--thumb-preview=<png>）。
            // 与 --glass-preview 同类：只渲染、不建窗口、不读配置，用于回归比对。
            var thumbArg = _startupArgs.FirstOrDefault(a =>
                a.StartsWith("--thumb-preview=", StringComparison.OrdinalIgnoreCase));
            if (thumbArg is not null)
            {
                try
                {
                    var file = thumbArg["--thumb-preview=".Length..].Trim('"');
                    ThumbnailPreviewRenderer.Render(file);
                    Shutdown(0);
                }
                catch (Exception ex)
                {
                    LogService.Error("缩略区对比图渲染失败。", ex);
                    Shutdown(1);
                }
                return;
            }

            // v1.15.0：把一张卡片从「保管库」迁到「桌面真实文件夹」（InPlace）。
            // 用法：--migrate-inplace=卡片名或 Id。一次性执行后退出，不做任何 UI 操作。
            // 迁移只做同卷 rename（0 字节），并逐条写 journal 以便回滚。
            var migrateArg = _startupArgs.FirstOrDefault(a =>
                a.StartsWith("--migrate-inplace=", StringComparison.OrdinalIgnoreCase));
            if (migrateArg is not null)
            {
                int code = 0;
                try
                {
                    int remaining = ProcessShutdown.WaitForOthers(TimeSpan.FromSeconds(6));
                    if (remaining > 0)
                        LogService.Warn($"--migrate-inplace：仍有 {remaining} 个实例未能结束，迁移可能不完整。");

                    var key = migrateArg["--migrate-inplace=".Length..].Trim('"');
                    var cfgService = new ConfigService();
                    var cfg = cfgService.Load();
                    var folder = cfg.Folders.FirstOrDefault(f =>
                        string.Equals(f.Id, key, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(f.Name, key, StringComparison.Ordinal));
                    if (folder is null)
                    {
                        LogService.Warn($"--migrate-inplace：找不到卡片“{key}”。");
                        code = 2;
                    }
                    else
                    {
                        var target = Path.Combine(VaultService.DesktopDirectory,
                            AppPaths.SanitizeFolderName(folder.Name));
                        var vault = new VaultService();
                        var journal = new List<string>();
                        int moved = vault.MigrateFolderInPlace(folder, target, journal, out var migrateError);
                        SetDirectoryHidden(target, true);
                        cfgService.Save(cfg);
                        try
                        {
                            File.WriteAllLines(Path.Combine(AppPaths.Root, "migrate-journal.log"), journal);
                        }
                        catch { }
                        LogService.Info($"--migrate-inplace：{folder.Name} 搬入 {moved} 项 → {target}" +
                                        $"（失败原因：{(string.IsNullOrEmpty(migrateError) ? "无" : migrateError)}）。");
                    }
                }
                catch (Exception ex)
                {
                    LogService.Error("--migrate-inplace 迁移失败。", ex);
                    code = 1;
                }
                Shutdown(code);
                return;
            }

            if (_startupArgs.Contains("--selftest", StringComparer.OrdinalIgnoreCase))
            {
                var code = SelfTestRunner.Run(Path.Combine(AppPaths.Root, "selftest.log"));
                try
                {
                    NativeMethods.AttachConsole(NativeMethods.ATTACH_PARENT_PROCESS);
                    Console.WriteLine($"DesktopBigFolder selftest result: {code}");
                }
                catch { }
                Shutdown(code);
                return;
            }

            // 卸载/修复流程使用：把保管库里的文件全部移回桌面后退出，不启动任何 UI。
            // 安装器的 [UninstallRun] 会调用它，避免卸载后文件留在数据目录里被一并清掉。
            if (_startupArgs.Contains("--restore-vault", StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    // 卸载前的最后一道保险：保管库文件若被残留实例占用，移动会失败并把
                    // 文件留在数据目录里，随后被卸载器删除 = 用户文件丢失。
                    // 因此先确保没有其它实例存活（最多 6 秒，超时强杀）。
                    int remaining = ProcessShutdown.WaitForOthers(TimeSpan.FromSeconds(6));
                    if (remaining > 0)
                        LogService.Warn($"--restore-vault：仍有 {remaining} 个实例未能结束，还原可能不完整。");

                    var cfgService = new ConfigService();
                    var cfg = cfgService.Load();
                    var vault = new VaultService();
                    int restored = vault.RestoreAll(cfg.Folders, keepStorage: false);
                    cfgService.Save(cfg);
                    LogService.Info($"命令行还原保管库：{restored} 个条目。");
                }
                catch (Exception ex)
                {
                    LogService.Error("命令行还原保管库失败。", ex);
                }
                Shutdown(0);
                return;
            }

            if (_startupArgs.Contains("--shutdown", StringComparer.OrdinalIgnoreCase))
            {
                // 修复：安装器/卸载器只等待"本进程"退出。旧实现发出 IPC 后立刻自退，
                // 旧实例仍在还原保管库，安装器便在新旧进程并行期间覆盖文件，
                // 于是弹出"请先终止这些进程"。
                // 现在改为：请求优雅退出（会还原保管库、清理托盘）→ 等旧实例真正消失 →
                // 超时才强杀，最后按清理结果返回退出码供安装器判断。
                // 快速路径：没有其它实例时不必等 IPC 连接超时，直接退出。
                if (ProcessShutdown.WaitForOthers(TimeSpan.Zero, forceKill: false) == 0)
                {
                    LogService.Info("--shutdown：未发现运行中的实例，直接退出。");
                    Shutdown(0);
                    return;
                }

                bool acknowledged = IpcClient.SendAndWaitAck("shutdown", 2500);
                int remaining = ProcessShutdown.WaitForOthers(TimeSpan.FromSeconds(12));
                LogService.Info($"--shutdown：IPC 应答={acknowledged}，清理后残留实例={remaining}");
                Shutdown(remaining == 0 ? 0 : 2);
                return;
            }

            if (_startupArgs.Contains("--version", StringComparer.OrdinalIgnoreCase))
            {
                // 版本号以程序集为准，避免代码里写死版本号与 csproj 不一致。
                LogService.Info($"DesktopBigFolder {typeof(App).Assembly.GetName().Version}");
                Shutdown(0);
                return;
            }

            // 缺陷 2：Windows UIPI 会阻止资源管理器（Medium）向提权进程投递 OLE 拖放，
            // 表现为“桌面图标拖不进大文件夹”。本程序的既定运行权限是普通用户，
            // 因此检测到提权时先请求以普通权限重启一次（放在单实例检测之前，
            // 避免重启出的新进程被旧实例的互斥体挡掉）。
            //
            // v1.5.0 修复：标记不再通过 explorer 命令行传递（explorer 会把多出来的开关
            // 当成无法解析的路径，退回打开“文档”文件夹），改为读一次性票券文件；
            // 同时按票券里的旧进程 Id 等待它退出，避免两个实例抢互斥体导致新进程空转退出。
            bool relaunched = _startupArgs.Contains("--relaunched-standard", StringComparer.OrdinalIgnoreCase);
            int relaunchSourcePid = 0;
            if (!relaunched)
                relaunched = RelaunchTicket.Consume(
                    RelaunchTicket.PathFor(AppPaths.Root), DateTime.UtcNow, out relaunchSourcePid);

            if (relaunched && relaunchSourcePid > 0 && relaunchSourcePid != Environment.ProcessId)
            {
                // 旧实例正在还原保管库/注销托盘，给它最多 8 秒；超时后继续启动，
                // 由下面的单实例逻辑决定是转发还是接管。
                bool exited = ProcessShutdown.WaitForProcess(relaunchSourcePid, TimeSpan.FromSeconds(8));
                LogService.Info($"重定向启动：等待旧实例 {relaunchSourcePid} 退出={exited}");
            }

            if (!relaunched && NativeMethods.IsProcessElevated())
            {
                if (TryRelaunchAsStandardUser())
                {
                    Shutdown(0);
                    return;
                }
                LogService.Warn("程序以管理员权限运行：从资源管理器拖入图标会被 Windows 拦截，建议以普通权限启动。");
            }

            _singleInstance = new SingleInstanceService();
            if (!_singleInstance.IsFirstInstance)
            {
                var command = _startupArgs.Contains("--new-folder-at-cursor", StringComparer.OrdinalIgnoreCase)
                    ? "new-folder-at-cursor"
                    : _startupArgs.Contains("--new-folder", StringComparer.OrdinalIgnoreCase)
                        ? "new-folder"
                        : _startupArgs.Contains("--toggle", StringComparer.OrdinalIgnoreCase) ? "toggle" : "activate";
                IpcClient.Send(command);
                _singleInstance.Dispose();
                _singleInstance = null;
                Shutdown(0);
                return;
            }

            // F3：原生 IDropTarget 需要 UI 线程初始化 OLE。失败时仍保留 WPF AllowDrop 回退。
            int oleResult = NativeMethods.OleInitialize(IntPtr.Zero);
            _oleInitialized = oleResult >= 0;
            if (!_oleInitialized)
                LogService.Warn($"OLE 初始化失败，拖放回退 WPF：0x{oleResult:X8}");

            InitializeRuntime();
        }
        catch (Exception ex)
        {
            LogService.Error("应用初始化失败。", ex);
            try
            {
                MessageBox.Show(
                    "大文件夹启动失败。详细信息已写入：\n" + AppPaths.LogDirectory,
                    "大文件夹", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch { }
            Shutdown(1);
        }
    }

    /// <summary>
    /// 通过资源管理器以普通权限重新启动自己。
    /// explorer.exe 运行在登录用户的 Medium 完整性下，由它创建的本程序进程同样是
    /// 普通权限，从而恢复 Explorer → 本程序的拖放通道（修复缺陷 2）。
    /// 失败时返回 false，调用方继续以提权状态运行（只影响拖放）。
    ///
    /// v1.5.0 修复：explorer.exe 只接受**单个**路径参数。原实现多传了
    /// "--relaunched-standard"，explorer 解析失败后按“打开失败”退回默认位置，
    /// 用户看到的是弹出“文档”文件夹而不是启动本程序。
    /// 现在改为 explorer 只收 exe 路径（等价于在资源管理器里双击它），
    /// “本次是重定向启动”改由一次性票券文件传递。
    /// </summary>
    private static bool TryRelaunchAsStandardUser()
    {
        var ticket = RelaunchTicket.PathFor(AppPaths.Root);
        try
        {
            var exe = ShellIntegrationService.CurrentExecutablePath;
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) return false;

            // 先发票券再启动：新进程可能瞬间就起来，票券必须先就位。
            if (!RelaunchTicket.Issue(ticket, Environment.ProcessId))
            {
                LogService.Warn("无法写入重定向启动标记，保持当前权限继续运行（拖入图标可能被 Windows 拦截）。");
                return false;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                // 只传 exe 路径，不加任何开关：这是 explorer 唯一可靠的“打开这个文件”形式。
                Arguments = "\"" + exe + "\"",
                UseShellExecute = true
            });
            LogService.Warn("检测到以管理员权限运行：已请求通过资源管理器以普通权限重新启动（修复拖放被 UIPI 阻止）。");
            return true;
        }
        catch (Exception ex)
        {
            // 没启动成功就撤销票券，避免几秒后用户手动启动时被误判为重定向启动。
            RelaunchTicket.Revoke(ticket);
            LogService.Warn($"以普通权限重启失败：{ex.GetType().Name}");
            return false;
        }
    }

    private void InitializeRuntime()
    {
        AppPaths.EnsureDirectories();
        _executablePath = ShellIntegrationService.CurrentExecutablePath;
        _configService = new ConfigService();
        _config = _configService.Load();
        // v1.15.0：InPlace 卡片的桌面目录必须保持隐藏——用户可能在资源管理器里
        // 手动取消过隐藏，启动时补一次，保证桌面只显示卡片本身。
        foreach (var folder in _config.Folders)
        {
            if (!string.IsNullOrWhiteSpace(folder.BackendDirectory))
                SetDirectoryHidden(folder.BackendDirectory, true);
        }
        RestoreRelativePositions();
        // v1.6.0 需求 3：旧配置里可能存在互相重叠的卡片（历史版本允许自由摆放），
        // 启动时先按“先出现者优先”把它们推开，保证“卡片互斥”从第一帧就成立。
        if (ResolveAllOverlaps("启动") > 0) _configService.Save(_config);

        _theme = new ThemeService();
        // v1.14.1：系统主题色/明暗在运行中变化时，卡片收不到 Application.Resources 的广播
        // （卡片在独立 HwndSource 里），必须由这里把新调色板再逐张下发一次。
        _theme.PaletteChanged += PushPaletteToWindows;
        _theme.SetCardTheme(_config.CardTheme);
        // v1.8.0：圆角缩放同理——它随调色板下发，晚设会让第一帧用满圆角再跳变。
        _theme.SetCornerRadiusScale(_config.CornerRadiusScale);
        // v1.17.0：模糊数值同时管卡片玻璃与展开背景，同样随调色板下发。
        _theme.SetBlurRadius(_config.PanelBlurRadius);
        // v1.18.0：表面形式与纯色透明度也要在第一帧之前定好，否则会先按默认渲染再跳变。
        _theme.SetCardStyle(_config.CardStyle);
        _theme.SetCardOpacity(_config.CardOpacity);
        // v1.17.0：动效开关是进程级标志，必须在第一帧之前写入。
        MotionProfile.SetEnabled(!_config.DisableAnimations);
        _theme.Apply();
        // v1.8.0：动画帧率跟随显示器刷新率；展开时还会再探一次，兼顾中途改刷新率。
        FrameRateService.Detect();
        _icons = new ShellIconService();
        _references = new ReferenceService();
        _references.ItemRemoved += OnReferenceRemoved;
        _desktopIcons = new DesktopIconService();
        _vault = new VaultService();

        // v4 启动核对：先把配置与保管库对齐（含“上次退出已移回桌面”的条目重新收纳），
        // 再做失效引用清理——顺序不能反，否则退出后重启会把保管库条目误判为失效。
        int reconciled = _vault.Reconcile(_config.Folders);
        if (reconciled > 0)
            LogService.Info($"启动核对：调整 {reconciled} 个收纳条目。");

        // 启动时清理一次失效引用（D4）：被收纳程序卸载后，这里会移除空图标条目。
        int removed = _references.RemoveInvalidAll(_config.Folders);
        if (removed > 0)
        {
            LogService.Info($"启动清理：移除 {removed} 个失效引用。");
            _configService.Save(_config);
        }

        // 退化条目（跨卷/公共桌面/旧版本遗留）仍用隐藏属性维持“已收纳”外观，
        // 异常退出后配置里可能保留 HiddenByApp 标记，启动时重新隐藏。
        _desktopIcons.RehideAllItems(_config.Folders);

        _shellIntegration = new ShellIntegrationService(_executablePath);
        _shellIntegration.Register();
        _startup = new StartupService();
        _launch = new LaunchService(_references);

        _watcher = new ReferenceWatcherService(Dispatcher);
        _watcher.Changed += OnReferencesMayChanged;
        _watcher.Rebuild(_config.Folders);

        // v1.5.0 资源优化：展开面板改为「首次单击卡片时创建」（见 EnsurePanel）。
        // 它是一整套 XAML 控件树 + 滚动区，常驻但绝大多数时间不可见；
        // 懒创建后，只用卡片的用户不会再为这个窗口付出内存与 WPF 初始化开销。

        // N1：参考线窗口只在拖动期间显示；不参与鼠标命中。
        _snapGuides = new SnapGuideWindow();

        // v1.10.0：壁纸变化监听（换图 / 幻灯片 / 聚焦 / 动态壁纸换帧）+ 可选的实时取帧。
        // 监听本身只读文件属性与系统通知，代价可忽略，所以常驻；
        // 实时取帧是重活，只在用户打开开关时启动。
        _wallpaper = new WallpaperWatcher(Dispatcher);
        _wallpaper.Changed += OnWallpaperChanged;
        _wallpaper.Start();

        // v1.19.0：恢复上次算好的壁纸放置偏移。卡片玻璃瓦片和展开背景共用这一份，
        // 启动时直接读配置，就不会出现“先按数学位置显示、校准完再跳一下”的观感。
        WallpaperPlacement.Restore(_config.WallpaperOffsetX, _config.WallpaperOffsetY,
            _config.WallpaperOffsetStamp, DisplayGeometry.Primary.BoundsDip);
        WallpaperPlacement.Changed += OnWallpaperPlacementChanged;

        _tray = new TrayIconService(_executablePath, _theme)
        {
            StateProvider = BuildTrayState
        };
        _tray.NewFolderRequested += () => CreateFolder(selectName: true);
        _tray.ToggleRequested += ToggleCards;
        _tray.ToggleNamesRequested += ToggleAllNames;
        _tray.ToggleItemNamesRequested += ToggleAllItemNames;
        _tray.ToggleLockRequested += ToggleLock;
        _tray.NameFontSizeRequested += SetAllNameSize;
        _tray.NameFontFamilyRequested += SetAllNameFont;
        _tray.CardThemeRequested += SetCardTheme;
        _tray.CardStyleRequested += SetCardStyle;
        _tray.CardOpacityRequested += SetCardOpacity;
        _tray.IconMaskRequested += SetIconMask;
        _tray.NameBackgroundOpacityRequested += SetNameBackgroundOpacity;
        _tray.PanelBlurRadiusRequested += SetPanelBlurRadius;
        _tray.CornerRadiusScaleRequested += SetCornerRadiusScale;
        _tray.ToggleAnimationsRequested += ToggleAnimations;
        _tray.ToggleShadowRequested += ToggleShadow;
        _tray.ToggleStartupRequested += ToggleStartup;
        _tray.ToggleLaunchToastRequested += ToggleLaunchToast;
        _tray.ExitRequested += ExitApplication;
        _tray.ExplorerRestarted += OnExplorerRestarted;

        _interaction = new DesktopInteractionWatcher(Dispatcher);
        _interaction.OutsideClicked += OnOutsideClicked;
        _interaction.Start();

        // N1/Q8：分辨率/DPI/任务栏变化后重新回算相对坐标并钳制回可见区域。
        try
        {
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            _displayChangeSubscribed = true;
        }
        catch (Exception ex)
        {
            LogService.Warn($"显示设置监听不可用：{ex.GetType().Name}");
        }

        // v1.11.0：壁纸校准要用“卡片矩形”把卡片自身排除掉，
        // 否则卡片的纯色表面会被当成壁纸平滑区，把配准带偏。
        BackdropService.CardsProvider = () => _windows
            .Where(w => w.IsHandleAlive)
            .Select(w => w.GetCardBounds())
            .Where(r => !r.IsEmpty)
            .ToList();

        CreateAllWindows();

        // v1.19.0：启动后（等桌面稳定一点）确认一次壁纸放置偏移。
        // 配置里已有同指纹的偏移时这一步几乎零成本，只是 stamp 比对。
        SchedulePlacementCalibration();

        // v1.18.0：如果上次退出时就是实时模糊形态，窗口建好后立刻把管线拉起来。
        if (_config.CardStyle == CardStyle.LiveBlur) SyncLiveBlur();

        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveNow();
        };

        _ipc = new IpcServer(Dispatcher);
        _ipc.CommandReceived += OnIpcCommand;

        if (_startupArgs.Contains("--new-folder-at-cursor", StringComparer.OrdinalIgnoreCase))
            CreateFolderAtCursor(selectName: true);
        else if (_startupArgs.Contains("--new-folder", StringComparer.OrdinalIgnoreCase))
            CreateFolder(selectName: true);
        // v1.9.0：--menu 直接在鼠标位置打开托盘菜单（托盘图标被系统拒绝注册时的备用入口）。
        if (_startupArgs.Contains("--menu", StringComparer.OrdinalIgnoreCase))
            Dispatcher.BeginInvoke(new Action(() => _tray?.ShowMenuAtCursor()), DispatcherPriority.Loaded);
        if (_startupArgs.Contains("--expand", StringComparer.OrdinalIgnoreCase))
        {
            var first = _config.Folders.FirstOrDefault();
            if (first is not null) OpenPanel(first);
        }

        LogService.Info($"大文件夹已启动（托盘模式，elevated={NativeMethods.IsProcessElevated()}）。");

        // v1.13.0：手动启动时给一次“已在托盘运行”的提示。
        // 托盘程序双击后屏幕上什么都不发生，用户很容易以为没启动而反复双击。
        if (ShouldShowLaunchToast())
        {
            Dispatcher.BeginInvoke(new Action(() =>
                    LaunchToastWindow.ShowToast(() => _tray?.ShowMenuAtCursor())),
                DispatcherPriority.Background);
        }

        // v1.12.1：启动阶段的图标解析、JIT 与首帧渲染会留下大量一次性页面，
        // 等界面稳定下来后在空闲优先级做一次整理，常驻内存能明显回落。
        ScheduleMemoryTrim(TimeSpan.FromSeconds(3));
        // v1.16.0：再往后一点预热展开背景，让「启动后第一次展开」也不必现算。
        ScheduleBackdropPrewarm();
        // v1.20.0：壁纸软件换图不改注册表，只能靠像素指纹发现变化。
        ScheduleSurfaceWatch();
    }

    private DispatcherTimer? _prewarmTimer;

    /// <summary>
    /// v1.16.0：启动后空闲时预热一次展开背景。
    ///
    /// 展开视图首次打开要跑「解码壁纸 → PrintWindow 抓 Progman 配准 → 合成整屏 BGRA
    /// → 整屏高斯模糊」，全在 UI 线程同步执行，用户点开时会明显顿一下。
    /// 这里趁用户还没开始操作先算好；4 秒后才动，遇到鼠标按下就顺延 2 秒（最多 3 次），
    /// 避免把拖动或点击打断。
    ///
    /// 必须在 UI 线程调用：<c>EnsureCalibration</c> 会读取卡片矩形（UI 对象）。
    /// </summary>
    private void ScheduleBackdropPrewarm()
    {
        _prewarmTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(4)
        };
        int deferrals = 0;
        _prewarmTimer.Tick += (_, _) =>
        {
            if (System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed
                && deferrals++ < 3)
            {
                _prewarmTimer!.Interval = TimeSpan.FromSeconds(2);
                return;
            }
            _prewarmTimer!.Stop();
            try
            {
                var display = DisplayGeometry.ForWindow(IntPtr.Zero);
                if (BackdropService.Prewarm(_config.PanelBlurRadius, display))
                {
                    // 预热留下的中间帧不再需要，只保留最终那张半分辨率图。
                    BackdropService.ReleaseFrames();
                    LogService.Info("展开背景已预热，下次展开可直接复用。");
                }
            }
            catch (Exception ex)
            {
                LogService.Warn($"展开背景预热失败：{ex.GetType().Name}");
            }
        };
        _prewarmTimer.Start();
    }

    // ---------------------------------------------------------------------
    // v1.20.0：壁纸层像素指纹轮询
    // ---------------------------------------------------------------------

    private DispatcherTimer? _surfaceTimer;
    private string _surfaceFingerprint = string.Empty;

    /// <summary>
    /// v1.20.0：每 2 秒比对一次壁纸层像素指纹，变了就重建玻璃瓦片与展开背景。
    ///
    /// 为什么不用 <see cref="WallpaperWatcher"/>：用户的壁纸软件换图时**并不改注册表**
    /// （本机实测注册表停在凌晨 4:19 那张，屏幕早已换成另一张），
    /// 因此文件变化事件不能作为刷新依据。这里只抓 64×64 一块，约 0.3ms，常驻开销可忽略。
    /// </summary>
    private void ScheduleSurfaceWatch()
    {
        _surfaceFingerprint = WallpaperSurface.Fingerprint();
        _surfaceTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _surfaceTimer.Tick += OnSurfaceTick;
        _surfaceTimer.Start();
    }

    private void OnSurfaceTick(object? sender, EventArgs e)
    {
        // 只有静态模糊形态依赖这份像素；纯色与实时模糊都不需要。
        if (_config.CardStyle != CardStyle.StaticBlur) return;

        try
        {
            string fingerprint = WallpaperSurface.Fingerprint();
            if (fingerprint == _surfaceFingerprint) return;

            // 锁屏 / 远程桌面 / DWM 拒绝时会抓不到：保持旧值，等它自行恢复。
            if (fingerprint == "unavailable") return;

            _surfaceFingerprint = fingerprint;
            GlassBackdropService.Invalidate();
            // v1.20.1：**不再**让展开背景跟着像素指纹失效。
            // 展开背景已回退为「解码壁纸文件」（A 方案），像素变了但壁纸文件没变时重解码
            // 只会白白丢掉已算好的整屏模糊图（展开要多等几百毫秒），画面还更不稳定。
            // 壁纸真的换了仍由 WallpaperWatcher → OnWallpaperChanged 走 InvalidateWallpaper。
            foreach (var window in _windows)
            {
                if (window.IsHandleAlive) window.Card.RefreshGlassBackdrop();
            }
            LogService.Info("壁纸层像素已变化，玻璃底面已刷新。");
        }
        catch (Exception ex)
        {
            LogService.Warn($"壁纸层指纹轮询失败：{ex.GetType().Name}");
        }
    }

    // ---------------------------------------------------------------------
    // v1.19.0：壁纸放置校准（卡片玻璃瓦片与展开背景共用同一份偏移）
    // ---------------------------------------------------------------------

    private DispatcherTimer? _placementTimer;
    private int _placementAttempts;

    /// <summary>
    /// 延迟做一次壁纸放置校准。启动、换壁纸、显示设置变化后各调用一次。
    ///
    /// 放在延迟回调里而不是启动路径上：校准要抓一次 Progman 全屏（约 100–300ms），
    /// 挡在启动首帧前面会让人觉得程序“卡了一下”。延迟期间卡片先用配置里的偏移，
    /// 有缓存时这里几乎不产生开销。
    /// </summary>
    private void SchedulePlacementCalibration(double delaySeconds = 1.5, bool resetAttempts = false)
    {
        if (resetAttempts) _placementAttempts = 0;
        _placementTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _placementTimer.Stop();
        _placementTimer.Interval = TimeSpan.FromSeconds(delaySeconds);
        _placementTimer.Tick -= OnPlacementTimerTick;
        _placementTimer.Tick += OnPlacementTimerTick;
        _placementTimer.Start();
    }

    private void OnPlacementTimerTick(object? sender, EventArgs e)
    {
        _placementTimer?.Stop();
        try
        {
            var display = DisplayGeometry.Primary;
            // 卡片矩形要排除：卡片自身的纯色/模糊表面也是平滑区，会把配准带偏。
            var cards = _windows
                .Where(w => w.IsHandleAlive)
                .Select(w => w.GetCardBounds())
                .Where(r => !r.IsEmpty)
                .ToList();
            _placementAttempts++;
            bool calibrated = WallpaperPlacement.Ensure(display, cards);

            // 校准失败通常是因为桌面被窗口占满。等用户关掉窗口后要能自愈，
            // 但也必须有限度：偏移真为 0 的机器永远返回 false，无限重试等于持续抓屏。
            if (!calibrated && _placementAttempts < 6 &&
                !WallpaperPlacement.HasOffsetFor(display.BoundsDip))
            {
                SchedulePlacementCalibration(30);
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"壁纸放置校准调度失败：{ex.GetType().Name}");
        }
    }

    /// <summary>
    /// 校准结果落地：写进配置、丢掉两边基于旧偏移的缓存、刷新所有卡片。
    /// </summary>
    private void OnWallpaperPlacementChanged()
    {
        _config.WallpaperOffsetX = WallpaperPlacement.OffsetX;
        _config.WallpaperOffsetY = WallpaperPlacement.OffsetY;
        _config.WallpaperOffsetStamp = WallpaperPlacement.Stamp;
        ScheduleSave();

        BackdropService.InvalidatePlacement();
        GlassBackdropService.Invalidate();
        foreach (var window in _windows) window.Card.RefreshGlassBackdrop();
        if (_panel is { IsVisible: true }) _panel.RefreshBackdropFromWallpaper();

        LogService.Info($"壁纸放置偏移已应用：({_config.WallpaperOffsetX:0.#}, {_config.WallpaperOffsetY:0.#}) DIP");
    }

    /// <summary>
    /// v1.13.0：这次启动算不算“用户手动启动”。
    ///
    /// 判据故意取得很窄：只要带任何开关就不算。开机自启带 --autostart、
    /// 安装器带 --register-startup、桌面右键菜单带 --new-folder-at-cursor，
    /// 都不是“双击一下图标”，弹提示只会打扰用户。
    /// </summary>
    private bool ShouldShowLaunchToast()
    {
        if (!_config.ShowLaunchToast) return false;
        foreach (var arg in _startupArgs)
        {
            if (string.IsNullOrWhiteSpace(arg)) continue;
            if (arg.StartsWith("-", StringComparison.Ordinal)) return false;
        }
        return true;
    }

    /// <summary>托盘“启动时显示提示”开关；打开时立刻预览一次，关掉时收起正在显示的提示。</summary>
    private void ToggleLaunchToast()
    {
        _config.ShowLaunchToast = !_config.ShowLaunchToast;
        ScheduleSave();
        LogService.Info($"启动提示：{(_config.ShowLaunchToast ? "开" : "关")}");
        if (_config.ShowLaunchToast)
            LaunchToastWindow.ShowToast(() => _tray?.ShowMenuAtCursor());
        else
            LaunchToastWindow.CloseCurrent();
    }

    private TrayMenuState BuildTrayState()
    {
        var first = _config.Folders.FirstOrDefault();
        return new TrayMenuState
        {
            CardsVisible = _cardsVisible,
            NamesVisible = _config.Folders.Count == 0 || _config.Folders.All(f => f.ShowName),
            ItemNamesVisible = _config.ShowItemNames,
            Locked = _config.Locked,
            NameBackgroundOpacity = _config.NameBackgroundOpacity,
            NameFontSize = first?.NameFontSize ?? _config.NameFontSize,
            NameFontFamily = first?.NameFontFamily ?? _config.NameFontFamily,
            StartWithWindows = _startup?.IsEnabled ?? false,
            IsDark = _theme?.IsDark ?? false,
            Theme = _config.CardTheme,
            Style = _config.CardStyle,
            CardOpacity = _config.CardOpacity,
            IconMask = _config.IconMask,
            PanelBlurRadius = _config.PanelBlurRadius,
            DisableAnimations = _config.DisableAnimations,
            CornerRadiusScale = _config.CornerRadiusScale,
            ShowShadow = _config.ShowShadow,
            ShowLaunchToast = _config.ShowLaunchToast,
            Version = AppVersionText
        };
    }

    /// <summary>
    /// v1.9.0：托盘标题上显示的版本号。
    /// 取程序集版本的前三段（1.9.0.0 → 1.9.0），与安装包/文件属性里的版本完全同源，
    /// 不会出现“界面写 1.9.0、程序集是 1.9.1”的不一致。
    /// </summary>
    private static string AppVersionText
    {
        get
        {
            var version = typeof(App).Assembly.GetName().Version;
            if (version is null) return string.Empty;
            return $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        }
    }

    private void CreateAllWindows()
    {
        if (_icons is null) return;
        foreach (var folder in _config.Folders)
            CreateWindow(folder);
    }

    private void CreateWindow(BigFolderModel folder)
    {
        if (_icons is null) return;
        if (_windows.Any(w => ReferenceEquals(w.Folder, folder))) return;
        try
        {
            ClampFolderToWorkArea(folder);
            var window = new BigFolderWindow(folder, _icons, WorkArea,
                (rect, disableSnap) => SnapFolder(folder, rect, disableSnap),
                OnSnapGuidesChanged,
                _config.ShowShadow,
                _theme?.Palette);
            window.Card.Configure(_config.Locked, _config.ShowItemNames, _config.NameBackgroundOpacity);
            // v1.9.0：遮罩在创建时就下发，避免第一帧先按默认值渲染再跳变。
            window.SetIconMask(_config.IconMask);
            // 需求 3：拖动过程中实时把候选位置推离邻居，卡片之间永远不重叠。
            window.Card.PlacementProvider = rect => ResolveCardRect(folder, rect);
            // 需求 2：图标在卡片内重排后需要落盘（顺序就是配置文件里的 Items 顺序）。
            window.Card.OrderChanged += _ => ScheduleSave();
            // 功能 9：点击任意卡片也应收起托盘右键菜单（原实现只认“点击桌面”）。
            window.Card.PreviewMouseDown += (_, _) => _tray?.CloseMenu();
            // v1.18.0：卡片位置/尺寸变了，实时模糊的抓取矩形要跟着改，否则会糊到隔壁。
            window.BoundsApplied += OnCardBoundsApplied;
            // v1.18.0：启动时就已经是实时模糊形态的话，新卡片要立刻从抓屏里排除。
            if (_config.CardStyle == CardStyle.LiveBlur) window.SetCaptureExcluded(true);
            window.ItemActivated += (_, f, item) => ActivateItem(f, item);
            window.ItemContextMenuRequested += (_, f, item, _) => ShowItemMenu(f, item, default);
            window.ExpandRequested += (_, f) => OpenPanel(f);
            window.CardContextMenuRequested += (_, f) => ShowFolderMenu(f);
            window.SelectionChanged += (_, f) => ClearOtherSelections(f);
            window.FolderChanged += (_, _) => ScheduleSave();
            window.ResizeCommitted += OnResizeCommitted;
            window.MoveCommitted += OnMoveCommitted;
            window.FilesDropped += (_, files) => AddFiles(folder, files);
            window.DeleteRequested += (_, f) => DeleteFolder(f);
            window.ItemDraggedOut += (_, f, item, point) => OnItemDroppedOutside(f, item, point);
            window.ItemDragMoved += (_, f, item, point) => OnItemDragMoved(f, item, point);
            window.ItemDragCanceled += (_, _) => ClearDropHighlight();
            window.SetVisible(_cardsVisible);
            _windows.Add(window);
        }
        catch (Exception ex)
        {
            LogService.Error($"创建卡片窗口失败：{folder.Name}", ex);
        }
    }

    private void ClearOtherSelections(BigFolderModel selected)
    {
        foreach (var window in _windows)
        {
            if (!ReferenceEquals(window.Folder, selected))
                window.Card.SetNameSelected(false);
        }
    }

    private void OnResizeCommitted(BigFolderWindow window, BigFolderModel folder, int rows, int cols, double x, double y)
    {
        folder.Rows = rows;
        folder.Columns = cols;
        folder.X = x;
        folder.Y = y;
        ClampFolderToWorkArea(folder);
        // 变大后的卡片可能压住邻居：提交时再解一次互斥，窗口按最终坐标重新定位。
        ResolveFolderPlacement(folder, "改行列");
        window.ApplyBounds();
        UpdateRelativePosition(folder);
        if (_panel?.IsOpen == true && ReferenceEquals(_panel.OperatingFolder, folder)) _panel.Refresh();
        ScheduleSave();
        RebuildWatchers();
    }

    private void ClampFolderToWorkArea(BigFolderModel folder)
    {
        var metrics = CardMetrics.Calculate(folder.Rows, folder.Columns, WorkArea, folder.ShowName,
            folder.NameFontSize);
        var area = WorkArea;
        folder.X = Math.Clamp(folder.X, area.Left + 16, Math.Max(area.Left + 16, area.Right - metrics.WindowWidth - 16));
        folder.Y = Math.Clamp(folder.Y, area.Top + 16, Math.Max(area.Top + 16, area.Bottom - metrics.WindowHeight - 16));
    }

    /// <summary>
    /// N1：把当前拖动卡片与其他卡片矩形交给纯计算器；WorkArea 为当前桌面工作区。
    /// 其他卡片的尺寸使用各自 R×C 与字号，保证 30pt 的名字行不会被忽略。
    /// </summary>
    private SnapResult SnapFolder(BigFolderModel moving, Rect cardRect, bool disableSnap)
    {
        var others = new List<Rect>();
        foreach (var folder in _config.Folders)
        {
            if (ReferenceEquals(folder, moving)) continue;
            var metrics = CardMetrics.Calculate(folder.Rows, folder.Columns, WorkArea,
                folder.ShowName, folder.NameFontSize);
            others.Add(new Rect(
                folder.X + CardMetrics.WindowMargin,
                folder.Y + CardMetrics.WindowMargin,
                metrics.CardWidth,
                metrics.CardHeight));
        }
        return SnapCalculator.Snap(cardRect, others, WorkArea, disableSnap);
    }

    // ---------------------------------------------------------------------
    // v1.6.0 需求 3：卡片之间互斥，不允许重叠。
    // 判定与推挤都交给纯计算器 CardOverlapResolver，这里只负责收集矩形与回写坐标。
    // ---------------------------------------------------------------------

    /// <summary>
    /// 卡片允许放置的区域：工作区按 16 DIP 内缩，与拖动吸附使用的可见边距保持一致，
    /// 避免“互斥钳制”与“吸附钳制”用两套边距互相拉锯。
    /// </summary>
    private Rect PlacementBounds
    {
        get
        {
            var area = WorkArea;
            const double margin = SnapCalculator.WorkAreaMargin;
            return new Rect(
                area.Left + margin,
                area.Top + margin,
                Math.Max(1, area.Width - margin * 2),
                Math.Max(1, area.Height - margin * 2));
        }
    }

    /// <summary>
    /// 除 <paramref name="moving"/> 之外的所有卡片窗口矩形（含名字行与 6 DIP 留白）。
    /// 用窗口矩形而不是可见卡片矩形：名字在卡片下方，只比可见区域时两张卡的名字仍会叠在一起。
    /// </summary>
    private List<Rect> OtherCardRects(BigFolderModel? moving)
    {
        var rects = new List<Rect>(_config.Folders.Count);
        foreach (var folder in _config.Folders)
        {
            if (moving is not null && ReferenceEquals(folder, moving)) continue;
            var metrics = CardMetrics.Calculate(folder.Rows, folder.Columns, WorkArea,
                folder.ShowName, folder.NameFontSize);
            rects.Add(new Rect(folder.X, folder.Y, metrics.WindowWidth, metrics.WindowHeight));
        }
        return rects;
    }

    /// <summary>把候选窗口矩形约束到“不与任何其他卡片重叠、且在可见区域内”的位置。</summary>
    private Rect ResolveCardRect(BigFolderModel moving, Rect proposed)
        => CardOverlapResolver.Resolve(proposed, OtherCardRects(moving), PlacementBounds);

    /// <summary>
    /// 提交移动 / 改行列 / 新建之后，按模型当前坐标再解一次重叠并回写。
    /// 改行列会让卡片变大，原本相邻的邻居可能被压住，所以这里不能只在移动时调用。
    /// </summary>
    private void ResolveFolderPlacement(BigFolderModel folder, string reason)
    {
        var metrics = CardMetrics.Calculate(folder.Rows, folder.Columns, WorkArea,
            folder.ShowName, folder.NameFontSize);
        var resolved = ResolveCardRect(folder,
            new Rect(folder.X, folder.Y, metrics.WindowWidth, metrics.WindowHeight));
        if (Math.Abs(resolved.X - folder.X) < 0.01 && Math.Abs(resolved.Y - folder.Y) < 0.01) return;

        folder.X = resolved.X;
        folder.Y = resolved.Y;
        UpdateRelativePosition(folder);
        LogService.Info($"卡片互斥：{reason}后“{folder.Name}”移动到 ({folder.X:0},{folder.Y:0})，避免与其他卡片重叠。");
    }

    /// <summary>
    /// 启动 / 分辨率变化后按列表顺序逐张解除重叠：先出现的卡片保留原位，后面的让位。
    /// 返回被挪动的卡片数量，便于写日志与决定是否落盘。
    /// </summary>
    private int ResolveAllOverlaps(string reason)
    {
        var placed = new List<Rect>(_config.Folders.Count);
        int moved = 0;
        foreach (var folder in _config.Folders)
        {
            var metrics = CardMetrics.Calculate(folder.Rows, folder.Columns, WorkArea,
                folder.ShowName, folder.NameFontSize);
            var rect = new Rect(folder.X, folder.Y, metrics.WindowWidth, metrics.WindowHeight);
            var resolved = CardOverlapResolver.Resolve(rect, placed, PlacementBounds);
            if (Math.Abs(resolved.X - folder.X) > 0.01 || Math.Abs(resolved.Y - folder.Y) > 0.01)
            {
                folder.X = resolved.X;
                folder.Y = resolved.Y;
                UpdateRelativePosition(folder);
                moved++;
                LogService.Info($"卡片互斥：{reason}后“{folder.Name}”移动到 ({folder.X:0},{folder.Y:0})。");
            }
            placed.Add(resolved);
        }
        return moved;
    }

    /// <summary>显示设置变化时把相对坐标重新映射到新的工作区，避免卡片留在屏幕外。</summary>
    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_exiting) return;
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_exiting) return;
                RestoreRelativePositions();
                foreach (var window in _windows)
                {
                    ClampFolderToWorkArea(window.Folder);
                    window.Card.Rebuild();
                    window.ApplyBounds();
                }
                // 分辨率变小后卡片可能被钳到同一处：重新解除重叠并让窗口跟上。
                if (ResolveAllOverlaps("显示设置变化") > 0)
                {
                    foreach (var window in _windows)
                        window.ApplyBounds();
                    ScheduleSave();
                }
                _snapGuides?.HideGuides();
                // 分辨率/缩放变了，壁纸的实际放置与瓦片尺寸都会变，缓存必须失效。
                GlassBackdropService.Invalidate();
                SchedulePlacementCalibration(0.8, resetAttempts: true);
                LogService.Info("显示设置变化：已重新钳制卡片位置。");
            }), DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            LogService.Warn($"处理显示设置变化失败：{ex.GetType().Name}");
        }
    }

    private void OnSnapGuidesChanged(double? verticalGuide, double? horizontalGuide)
    {
        if (verticalGuide is null && horizontalGuide is null)
            _snapGuides?.HideGuides();
        else
            _snapGuides?.ShowGuides(verticalGuide, horizontalGuide, WorkArea);
    }

    private void OnMoveCommitted(BigFolderWindow window, BigFolderModel folder, double x, double y)
    {
        folder.X = x;
        folder.Y = y;
        ClampFolderToWorkArea(folder);
        // 互斥兜底：拖动过程中已被约束，这里再解一次，确保任何路径（例如刚好卡在边界）也不重叠。
        ResolveFolderPlacement(folder, "移动");
        window.ApplyBounds();
        _snapGuides?.HideGuides();
        UpdateRelativePosition(folder);
        ScheduleSave();
    }

    /// <summary>
    /// Q8/N1：新配置同时记录相对工作区偏移。启动时优先用相对偏移回算，
    /// 分辨率或任务栏变化后仍能把卡片放回可见区域；旧配置没有相对值时保持绝对坐标兼容。
    /// </summary>
    private void RestoreRelativePositions()
    {
        var area = WorkArea;
        foreach (var folder in _config.Folders)
        {
            if (folder.RelativeX is double rx && folder.RelativeY is double ry &&
                double.IsFinite(rx) && double.IsFinite(ry))
            {
                folder.X = area.Left + rx;
                folder.Y = area.Top + ry;
            }
        }
    }

    private void UpdateRelativePosition(BigFolderModel folder)
    {
        var area = WorkArea;
        folder.MonitorDevice ??= "PRIMARY";
        folder.RelativeX = folder.X - area.Left;
        folder.RelativeY = folder.Y - area.Top;
    }

    private void ActivateItem(BigFolderModel folder, IconReference item)
    {
        if (_launch is null) return;
        if (_launch.TryActivate(folder, item))
        {
            // v1.13.4：启动已提交，展开面板应当自动收回去——用户的视线已经
            // 离开面板转向启动的应用，面板继续挡着桌面只会碍事。
            // 只收展开面板：卡片本身是常驻桌面，双击图标后不该消失。
            if (_panel?.IsOpen == true && ReferenceEquals(_panel.OperatingFolder, folder))
                _panel.HidePanel();
            return;
        }
        RefreshWindow(folder);
        ScheduleSave();
    }

    private void AddFiles(BigFolderModel folder, string[] files)
    {
        if (_references is null) return;
        if (_config.Locked)
        {
            LogService.Info("大文件夹已锁定，忽略拖入。");
            return;
        }

        // 功能 4：条目真正加入后才收纳（移入保管库）；onAdded 避免“移动成功但引用被拒绝”。
        // onSkipped 把被拒绝的路径与原因写进日志，满足“不得静默跳过”。
        int added = _references.AddPaths(folder, files,
            item => StoreItem(folder, item),
            (path, reason) => LogService.Warn($"跳过拖入项：{path}；原因：{reason}"));
        if (added <= 0) return;
        RefreshWindow(folder);
        RebuildWatchers();
        _panel?.Refresh();
        ScheduleSave();
        LogService.Info($"添加 {added} 个引用到大文件夹“{folder.Name}”。");
    }

    /// <summary>
    /// 把新加入的条目收纳进保管库（真实移动文件，桌面图标因此必然消失）。
    /// 非桌面目录的条目、跨卷条目、无写权限的公共桌面条目会退化为“引用 + 隐藏属性”，
    /// 并在日志里写明原因，不静默当作已隐藏。
    /// </summary>
    private void StoreItem(BigFolderModel folder, IconReference item)
    {
        if (_vault is null) return;

        // v1.15.0：卡片配了 InPlace 目录（桌面上的真实文件夹）→ 直接搬进去，
        // 不再经过保管库。同卷 rename，0 字节；跨卷会被拒绝并退化为引用。
        if (!string.IsNullOrWhiteSpace(folder.BackendDirectory))
        {
            if (_vault.TryStoreInPlace(folder, item, out var inPlaceError))
                return;
            if (!DesktopIconService.IsOnDesktop(item.SourcePath))
            {
                item.Storage = ItemStorage.Reference;
                LogService.Info($"非桌面条目保持纯引用：{item.SourcePath}");
                return;
            }
            item.Storage = ItemStorage.Reference;
            LogService.Warn($"无法搬入桌面文件夹（{inPlaceError}），退化为隐藏属性：{item.SourcePath}");
            if (!TryHideFallback(item))
                LogService.Warn($"该条目在本机无法隐藏，桌面仍会显示：{item.SourcePath}");
            return;
        }

        if (_vault.TryStore(folder, item, out var error))
            return;

        if (!DesktopIconService.IsOnDesktop(item.SourcePath))
        {
            // 从资源管理器其他目录拖入：只登记引用，不动用户文件（A3）。
            item.Storage = ItemStorage.Reference;
            LogService.Info($"非桌面条目保持纯引用：{item.SourcePath}");
            return;
        }

        item.Storage = ItemStorage.Reference;
        LogService.Warn($"无法收纳到保管库（{error}），退化为隐藏属性：{item.SourcePath}");
        if (!TryHideFallback(item))
            LogService.Warn($"该条目在本机无法隐藏，桌面仍会显示：{item.SourcePath}");
    }

    /// <summary>
    /// 退化隐藏：仅在“不显示隐藏文件”的资源管理器设置下有效。
    /// 返回 false 表示用户开了“显示隐藏文件”或没有写权限，图标只会变淡/仍在。
    /// </summary>
    private bool TryHideFallback(IconReference item)
    {
        if (_desktopIcons?.TryHideItem(item) != true) return false;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
            if (key?.GetValue("Hidden") is int hidden && hidden == 1)
            {
                LogService.Warn("检测到“显示隐藏的文件”已开启：退化隐藏的图标只会变淡而不会消失（保管库收纳不受影响）。");
                return false;
            }
        }
        catch { }
        return true;
    }

    /// <summary>
    /// 功能 4：把条目“取出”大文件夹。
    /// 保管库条目会先把文件移回桌面，再从视图移除；纯引用条目只恢复隐藏属性。
    /// 拖出松手与右键“从大文件夹移除”共用此逻辑。
    ///
    /// 注意：这里不再对桌面文件发起 OLE 复制拖放，所以不会再弹出
    /// “源文件名与目标文件名相同”的系统提示（原实现在把 .lnk 拖回桌面时必然触发）。
    /// </summary>
    // ---------------------------------------------------------------------
    // v1.14.1：跨大文件夹拖动
    // ---------------------------------------------------------------------

    /// <summary>当前被高亮的“松手会落入”的文件夹（避免每次鼠标移动都重设所有卡片）。</summary>
    private BigFolderModel? _highlightedDropFolder;

    /// <summary>
    /// 拖动中：找出指针下的大文件夹并高亮，让用户知道松手会把图标放进哪里。
    /// 展开视图淡出后也走这里（卡片此时才重新可见）。
    /// </summary>
    private void OnItemDragMoved(BigFolderModel folder, IconReference item, Point screenPoint)
        => UpdateDropHighlight(screenPoint, folder);

    private void UpdateDropHighlight(Point screenPoint, BigFolderModel? exclude)
    {
        var target = FindFolderAtScreen(screenPoint, exclude);
        if (ReferenceEquals(target, _highlightedDropFolder)) return;
        _highlightedDropFolder = target;
        foreach (var window in _windows)
            window.SetDropTargetHighlight(target is not null && ReferenceEquals(window.Folder, target));
    }

    private void ClearDropHighlight()
    {
        if (_highlightedDropFolder is null) return;
        _highlightedDropFolder = null;
        foreach (var window in _windows) window.SetDropTargetHighlight(false);
    }

    /// <summary>
    /// 由屏幕物理像素点找出覆盖它的大文件夹卡片。
    /// 用窗口 HWND 的屏幕矩形判断，而不是 WPF 的逻辑坐标——
    /// 多显示器不同缩放比例时，逻辑坐标与物理坐标并不等价。
    /// </summary>
    private BigFolderModel? FindFolderAtScreen(Point screenPoint, BigFolderModel? exclude)
    {
        foreach (var window in _windows)
        {
            if (!window.IsShown) continue;
            if (exclude is not null && ReferenceEquals(window.Folder, exclude)) continue;
            var hwnd = window.Handle;
            if (hwnd == IntPtr.Zero) continue;
            if (!NativeMethods.GetWindowRect(hwnd, out var rect)) continue;
            if (screenPoint.X >= rect.Left && screenPoint.X < rect.Right &&
                screenPoint.Y >= rect.Top && screenPoint.Y < rect.Bottom)
                return window.Folder;
        }
        return null;
    }

    /// <summary>
    /// 松手：落点在另一个大文件夹上就移动过去，否则仍按“取出到桌面”处理。
    /// 两个大文件夹之间移动只是改变归属，文件本身不离开桌面/保管库。
    /// </summary>
    private void OnItemDroppedOutside(BigFolderModel folder, IconReference item, Point screenPoint)
    {
        var target = FindFolderAtScreen(screenPoint, folder);
        ClearDropHighlight();
        if (target is null)
        {
            TakeOutItem(folder, item, "拖出");
            return;
        }
        MoveItemBetweenFolders(folder, target, item);
    }

    /// <summary>把条目从一个大文件夹移入另一个（保管库条目会同时搬运文件）。</summary>
    private void MoveItemBetweenFolders(BigFolderModel from, BigFolderModel to, IconReference item)
    {
        if (_config.Locked || ReferenceEquals(from, to)) return;
        if (!from.Items.Contains(item)) return;
        // 目标已满（网格 6×6 上限）时拒绝，避免卡片越来越大。
        if (to.Items.Count >= GridLayoutCalculator.MaxRows * GridLayoutCalculator.MaxColumns)
        {
            LogService.Warn($"跨大文件夹移动被拒绝：目标「{to.Name}」已满（{to.Items.Count} 项）。");
            return;
        }

        if (item.Storage == ItemStorage.Vault)
        {
            string error = "保管库服务未初始化";
            if (_vault is null || !_vault.TryRelocate(item, to, out error))
            {
                LogService.Warn($"跨大文件夹移动失败：{item.DisplayName}；{error}");
                MessageBox.Show(
                    $"无法把“{item.DisplayName}”移入“{to.Name}”。\n\n原因：{error}\n\n" +
                    "图标仍在原大文件夹中，文件未丢失。",
                    "移动失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        from.Items.Remove(item);
        to.Items.Add(item);
        from.NotifyItemsChanged();
        to.NotifyItemsChanged();
        RefreshWindow(from);
        RefreshWindow(to);
        RebuildWatchers();
        _panel?.Refresh();
        ScheduleSave();
        LogService.Info($"跨大文件夹移动：{item.DisplayName}「{from.Name}」→「{to.Name}」");
    }

    /// <summary>失效引用被移除时恢复桌面图标，避免文件“消失”但大文件夹也不再显示。</summary>
    private void OnReferenceRemoved(IconReference item)
    {
        if (item.Storage == ItemStorage.Vault)
        {
            // 失效的保管库条目也要把文件尽力移回桌面，不能让文件留在保管库里失联。
            _vault?.TryRestore(item, keepStorage: false, out _);
            return;
        }
        _desktopIcons?.TryRestoreItem(item);
    }

    /// <summary>
    /// 取出实现：先还原文件，再移除条目。
    /// 还原失败时保留条目，避免文件留在保管库而视图里再也找不到。
    /// </summary>
    private void TakeOutItem(BigFolderModel folder, IconReference item, string reason)
    {
        if (_config.Locked) return;
        if (!folder.Items.Contains(item)) return;

        if (item.Storage == ItemStorage.Vault)
        {
            var error = "保管库服务未初始化";
            if (_vault is null || !_vault.TryRestore(item, keepStorage: false, out error))
            {
                LogService.Warn($"取出失败，条目已保留：{item.DisplayName}；{error}");
                MessageBox.Show(
                    $"无法把“{item.DisplayName}”移回桌面，条目已保留。\n\n原因：{error}\n\n" +
                    "文件仍在保管库中，未丢失；请检查目标目录权限后重试。",
                    "取出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        else
        {
            // 纯引用条目：只恢复本程序设置的隐藏属性，文件本来就在原处。
            _desktopIcons?.TryRestoreItem(item);
        }

        folder.Items.Remove(item);
        folder.NotifyItemsChanged();
        RefreshWindow(folder);
        RebuildWatchers();
        _panel?.Refresh();
        ScheduleSave();
        LogService.Info($"{reason}并还原到桌面：{item.DisplayName}");
    }

    /// <summary>
    /// 懒创建展开面板并只做一次事件接线。
    /// 面板是常驻但绝大多数时间隐藏的重型窗口，启动即创建会白白占用内存，
    /// 因此推迟到用户第一次单击卡片时才真正建出来（锁定状态按当前配置下发）。
    /// </summary>
    private ExpandedPanelWindow EnsurePanel()
    {
        if (_panel is not null) return _panel;

        var panel = new ExpandedPanelWindow();
        panel.SetLocked(_config.Locked);
        panel.ApplyIconMask(_config.IconMask);
        panel.ItemActivated += ActivateItem;
        panel.ItemContextMenuRequested += ShowItemMenu;
        panel.FilesDropped += AddFiles;
        panel.ItemDraggedOut += OnItemDroppedOutside;
        // v1.14.1：面板淡出后拖动仍在继续，指针下的卡片要跟着高亮。
        panel.ItemDragMoved += OnItemDragMoved;
        panel.ItemDragCanceled += _ => ClearDropHighlight();
        // v1.7.0：展开视图内拖动排序后，Items 顺序变了，需要落盘。
        panel.OrderChanged += _ => ScheduleSave();
        // v1.12.1：面板是一整屏的重型窗口（含全屏层与背景位图），收起后长期占着内存没有意义。
        // 先保留 30 秒应对“收起又立刻展开”，之后彻底关闭并置空，下次展开按需重建。
        panel.IsVisibleChanged += (_, _) => OnPanelVisibilityChanged(panel);
        _panel = panel;
        LogService.Info("展开面板首次创建。");
        return panel;
    }

    private void OpenPanel(BigFolderModel folder)
    {
        if (_icons is null) return;
        // v1.16.2：展开时收起共享提示，面板盖上来之前不留残影。
        Controls.HoverTip.Cancel();
        if (_references is not null)
        {
            int removed = _references.RemoveInvalid(folder);
            if (removed > 0)
            {
                RefreshWindow(folder);
                ScheduleSave();
                RebuildWatchers();
            }
        }
        // v1.5.0：把被点击卡片的屏幕矩形传给面板，用作展开动效的缩放定点
        // （取卡片远离屏幕中心的那一角）。找不到窗口时面板会退回自身的远角。
        var owner = _windows.FirstOrDefault(w => ReferenceEquals(w.Folder, folder));
        LogService.Info($"展开：{folder.Name}（{folder.Items.Count} 项）");
        // v1.8.0：按卡片所在显示器取几何（整屏/工作区/DPI/刷新率），
        // 不再固定用主显示器工作区——副屏或不同缩放比例下会错位。
        var display = DisplayGeometry.ForWindow(owner?.Handle ?? IntPtr.Zero);
        EnsurePanel().ShowFor(folder, _icons, display, owner?.GetCardBounds(),
            _config.PanelBlurRadius);
    }

    private void OnOutsideClicked()
    {
        _tray?.CloseMenu();
        if (_panel?.IsOpen == true)
            _panel.HidePanel();
    }

    private void ToggleCards() => SetCardsVisible(!_cardsVisible);

    private void SetCardsVisible(bool visible)
    {
        _cardsVisible = visible;
        if (!visible) _panel?.HidePanel();
        if (visible && _windows.Count == 0) CreateAllWindows();
        foreach (var window in _windows)
            window.SetVisible(visible);
    }

    private void CreateFolder(bool selectName, Point? position = null)
    {
        if (_configService is null) return;
        var metrics = CardMetrics.Calculate(3, 3, WorkArea, _config.ShowNames, _config.NameFontSize);
        var target = position ?? FindFreePosition(metrics);
        var folder = new BigFolderModel
        {
            Name = "新建大文件夹",
            Rows = 3,
            Columns = 3,
            X = target.X,
            Y = target.Y,
            ShowName = _config.ShowNames,
            NameFontSize = _config.NameFontSize,
            NameFontFamily = _config.NameFontFamily
        };
        ClampFolderToWorkArea(folder);
        UpdateRelativePosition(folder);
        _config.Folders.Add(folder);
        // 新建位置通常已经避开邻居；万一空位计算失败（桌面被占满）这里再兜一次。
        ResolveFolderPlacement(folder, "新建");
        _cardsVisible = true;
        foreach (var existing in _windows) existing.SetVisible(true);
        CreateWindow(folder);
        ScheduleSave();
        RebuildWatchers();

        if (selectName)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var window = _windows.FirstOrDefault(w => ReferenceEquals(w.Folder, folder));
                if (window is null) return;
                // 修复 3：先让卡片窗口拿到键盘焦点，重命名编辑框才能真正获得输入焦点；
                // 否则编辑框会一直停在名字上（看起来像一层半透明背景）。
                window.ActivateForInput();
                window.Card.SetNameSelected(true);
                ClearOtherSelections(folder);
                window.Card.BeginRename();
            }), DispatcherPriority.Loaded);
        }
        LogService.Info("已创建新的大文件夹。");
    }

    /// <summary>
    /// F4：桌面右键菜单执行时鼠标仍在点击位置；取当前光标并换算成 DIP，
    /// 让新建卡片中心对齐右键位置，而不是固定落在“第一个空位”。
    /// </summary>
    private void CreateFolderAtCursor(bool selectName)
    {
        var cursor = GetCursorPositionDip();
        var metrics = CardMetrics.Calculate(3, 3, WorkArea, _config.ShowNames, _config.NameFontSize);
        var position = new Point(cursor.X - metrics.WindowWidth / 2, cursor.Y - metrics.WindowHeight / 2);
        CreateFolder(selectName, position);
    }

    private static Point GetCursorPositionDip()
    {
        try
        {
            if (NativeMethods.GetCursorPos(out var point))
            {
                // 以系统 DPI 换算主屏/同 DPI 桌面；不同 DPI 的副屏由后续窗口定位再次校正。
                double scale = Math.Max(1.0, NativeMethods.GetDpiForSystem() / 96.0);
                return new Point(point.X / scale, point.Y / scale);
            }
        }
        catch { }
        var area = SystemParameters.WorkArea;
        return new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
    }

    private Point FindFreePosition(CardMetrics metrics)
    {
        var area = WorkArea;
        const double gap = 24;
        double startX = area.Left + gap;
        double startY = area.Top + gap;
        double maxX = area.Right - metrics.WindowWidth - gap;
        double maxY = area.Bottom - metrics.WindowHeight - gap;

        for (double y = startY; y <= maxY; y += metrics.WindowHeight + gap)
        {
            for (double x = startX; x <= maxX; x += metrics.WindowWidth + gap)
            {
                var candidate = new Rect(x, y, metrics.WindowWidth, metrics.WindowHeight);
                bool overlap = _config.Folders.Any(f =>
                {
                    var m = CardMetrics.Calculate(f.Rows, f.Columns, WorkArea, f.ShowName, f.NameFontSize);
                    var r = new Rect(f.X, f.Y, m.WindowWidth, m.WindowHeight);
                    r.Inflate(8, 8);
                    return r.IntersectsWith(candidate);
                });
                if (!overlap) return new Point(x, y);
            }
        }
        return new Point(Math.Max(area.Left + 24, startX), Math.Max(area.Top + 24, startY));
    }

    private void ShowFolderMenu(BigFolderModel folder)
    {
        var window = _windows.FirstOrDefault(w => ReferenceEquals(w.Folder, folder));
        if (window is null) return;
        bool locked = _config.Locked;
        var menu = new ContextMenu { StaysOpen = false };
        menu.SetResourceReference(FrameworkElement.StyleProperty, "TrayContextMenuStyle");

        var rename = new MenuItem { Header = "重命名", IsEnabled = !locked };
        rename.Click += (_, _) =>
        {
            window.Card.SetNameSelected(true);
            ClearOtherSelections(folder);
            window.Card.BeginRename();
        };
        menu.Items.Add(rename);

        var expand = new MenuItem { Header = "展开全部", IsEnabled = folder.Items.Count > 0 };
        expand.Click += (_, _) => OpenPanel(folder);
        menu.Items.Add(expand);

        menu.Items.Add(new Separator());
        var names = new MenuItem
        {
            Header = UiText.ShowFolderName,
            IsCheckable = true,
            IsChecked = folder.ShowName,
            IsEnabled = !locked
        };
        MenuSwitch.SetIsSwitch(names, true);
        names.Click += (_, _) =>
        {
            folder.ShowName = !folder.ShowName;
            window.Card.Rebuild();
            window.ApplyBounds();
            _panel?.Refresh();
            ScheduleSave();
        };
        menu.Items.Add(names);

        var sizes = new MenuItem { Header = UiText.NameSizeMenu, IsEnabled = !locked };
        MenuValue.SetValue(sizes, $"{folder.NameFontSize:0} pt");
        foreach (var size in NameStyle.FontSizeChoices)
        {
            var item = new MenuItem
            {
                Header = $"{size:0} pt",
                IsCheckable = true,
                IsChecked = Math.Abs(folder.NameFontSize - size) < 0.1
            };
            var captured = size;
            item.Click += (_, _) =>
            {
                folder.NameFontSize = captured;
                window.Card.Rebuild();
                window.ApplyBounds();
                ScheduleSave();
            };
            sizes.Items.Add(item);
        }
        menu.Items.Add(sizes);

        var fonts = new MenuItem { Header = UiText.NameFontMenu, IsEnabled = !locked };
        MenuValue.SetValue(fonts, folder.NameFontFamily);
        foreach (var font in (_theme?.GetFontChoices() ?? Array.Empty<string>()).Take(14))
        {
            var item = new MenuItem
            {
                Header = font,
                IsCheckable = true,
                IsChecked = string.Equals(font, folder.NameFontFamily, StringComparison.OrdinalIgnoreCase)
            };
            var captured = font;
            item.Click += (_, _) =>
            {
                folder.NameFontFamily = captured;
                window.Card.Rebuild();
                window.ApplyBounds();
                ScheduleSave();
            };
            fonts.Items.Add(item);
        }
        menu.Items.Add(fonts);

        menu.Items.Add(new Separator());
        var create = new MenuItem { Header = UiText.NewFolder };
        create.Click += (_, _) => CreateFolder(selectName: true);
        menu.Items.Add(create);

        var refresh = new MenuItem { Header = "刷新引用" };
        refresh.Click += (_, _) => RefreshReferences();
        menu.Items.Add(refresh);

        var delete = new MenuItem { Header = "删除此大文件夹…", IsEnabled = !locked };
        delete.Click += (_, _) => DeleteFolder(folder);
        menu.Items.Add(delete);

        // v1.10.0：开关轨道色 / 单选项选中底色统一下发（弹出层里 DynamicResource 不可靠）。
        MenuSwitch.ApplyVisuals(menu);

        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    /// <summary>
    /// 功能 3：图标右键菜单 = 本程序命令 + 该条目原本的 Windows 右键菜单项。
    /// 两者放进同一个原生 HMENU（自定义 id 从 0x9001 起，避开 Shell 的 1..0x7FFF），
    /// 用户不再需要再点一级“Windows 右键菜单（更多）”子菜单。
    /// 原生菜单建立失败时回退纯 WPF 菜单，保证功能不退化。
    /// </summary>
    private void ShowItemMenu(BigFolderModel folder, IconReference item, Point _)
    {
        const int cmdOpen = 0x9001;
        const int cmdReveal = 0x9002;
        const int cmdRemove = 0x9003;

        if (!NativeMethods.GetCursorPos(out var point))
        {
            ShowItemMenuFallback(folder, item);
            return;
        }

        var topCommands = new List<ShellMenuCommand>
        {
            new(cmdOpen, "打开"),
            new(cmdReveal, "在资源管理器中显示")
        };
        var bottomCommands = _config.Locked
            ? null
            : new List<ShellMenuCommand> { new(cmdRemove, UiText.RemoveItem) };

        bool fromPanel = IsPanelShowing(folder);
        int choice = ShellContextMenu.Show(item.SourcePath, point.X, point.Y, topCommands, bottomCommands);
        switch (choice)
        {
            case ShellContextMenu.ResultFailed:
                LogService.Warn("原生右键菜单不可用，回退 WPF 菜单。");
                ShowItemMenuFallback(folder, item);
                break;
            case cmdOpen:
                ActivateItem(folder, item);
                break;
            case cmdReveal:
                _launch?.RevealInExplorer(item);
                break;
            case cmdRemove:
                RemoveItemFromFolder(folder, item);
                break;
        }

        // v1.17.0：从展开视图里选完右键菜单的任一项后，把摊开的图标全部收起。
        // 放在动作之后：打开程序/在资源管理器显示都需要先拿到路径，收起不会影响它们。
        if (fromPanel && IsPanelShowing(folder)) _panel?.HidePanel();
    }

    /// <summary>当前展开视图是否正显示这张大文件夹。</summary>
    private bool IsPanelShowing(BigFolderModel folder)
        => _panel is { IsOpen: true } && ReferenceEquals(_panel.OperatingFolder, folder);

    /// <summary>功能 4：右键“从大文件夹移除”等同于取出，文件会回到桌面。</summary>
    private void RemoveItemFromFolder(BigFolderModel folder, IconReference item)
        => TakeOutItem(folder, item, "移除");

    /// <summary>原生菜单建立失败时的兜底菜单：只包含本程序自己的命令。</summary>
    private void ShowItemMenuFallback(BigFolderModel folder, IconReference item)
    {
        var menu = new ContextMenu { StaysOpen = false };
        menu.SetResourceReference(FrameworkElement.StyleProperty, "TrayContextMenuStyle");

        bool fromPanel = IsPanelShowing(folder);
        var open = new MenuItem { Header = "打开" };
        open.Click += (_, _) =>
        {
            ActivateItem(folder, item);
            if (fromPanel && IsPanelShowing(folder)) _panel?.HidePanel();
        };
        menu.Items.Add(open);

        var reveal = new MenuItem { Header = "在资源管理器中显示" };
        reveal.Click += (_, _) =>
        {
            _launch?.RevealInExplorer(item);
            if (fromPanel && IsPanelShowing(folder)) _panel?.HidePanel();
        };
        menu.Items.Add(reveal);

        menu.Items.Add(new Separator());
        var remove = new MenuItem
        {
            Header = "从大文件夹移除",
            IsEnabled = !_config.Locked
        };
        remove.Click += (_, _) =>
        {
            RemoveItemFromFolder(folder, item);
            if (fromPanel && IsPanelShowing(folder)) _panel?.HidePanel();
        };
        menu.Items.Add(remove);

        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    /// <summary>
    /// v1.15.0：隐藏/取消隐藏卡片的后端目录。
    /// InPlace 模型下桌面上只藏这**一个**图标，而不是逐个隐藏 N 个条目。
    ///
    /// v1.15.1：掩码为 `Hidden + System`（见 <see cref="VaultService.BackendHideMask"/>）。
    /// v1.15.2：收口到 <see cref="VaultService.SetBackendHidden"/>，隐藏与恢复共用同一掩码。
    /// </summary>
    private static void SetDirectoryHidden(string directory, bool hidden)
        => VaultService.SetBackendHidden(directory, hidden);

    /// <summary>
    /// v1.15.2：退出时把 InPlace 卡片的后端目录恢复为**可见**。
    ///
    /// 与启动时的 <c>SetDirectoryHidden(..., true)</c> 成对：程序运行期间桌面保持干净，
    /// 程序一退出就把文件夹还原出来——用户随时能在桌面上打开、备份、取走文件。
    /// 只改属性位（0 字节），不搬任何文件，也不影响 InPlace 的「退出不还原」语义。
    /// 崩溃/被强杀时这段代码不会执行，目录会保持隐身；此时重新启动一次程序再正常退出即可恢复。
    /// </summary>
    private void ReleaseBackendDirectories()
    {
        int released = 0;
        foreach (var folder in _config.Folders)
        {
            if (string.IsNullOrWhiteSpace(folder.BackendDirectory)) continue;
            SetDirectoryHidden(folder.BackendDirectory, false);
            released++;
        }
        if (released > 0)
            LogService.Info($"已恢复 {released} 个卡片目录为可见（文件仍留在原处）。");
    }

    /// <summary>
    /// 删除卡片后收尾：取消隐藏，目录为空才删除；非空（有外部文件）就保留并告警。
    /// 绝不递归删除用户目录。
    /// </summary>
    private static void RetireBackendDirectory(string directory)
    {
        try
        {
            var info = new DirectoryInfo(directory);
            if (!info.Exists) return;
            // 与 SetDirectoryHidden 对称：Hidden + System 一起去掉，
            // 否则目录会以「系统文件夹」身份留在桌面上，普通删除还会弹二次确认。
            VaultService.SetBackendHidden(directory, false);
            if (info.EnumerateFileSystemInfos().Any())
            {
                LogService.Warn($"卡片目录非空，已保留：{directory}");
                return;
            }
            info.Delete();
            LogService.Info($"已移除空卡片目录：{directory}");
        }
        catch (Exception ex)
        {
            LogService.Warn($"移除卡片目录失败：{directory}；{ex.GetType().Name}");
        }
    }

    private void DeleteFolder(BigFolderModel folder)
    {
        if (_config.Locked)
        {
            LogService.Info("大文件夹已锁定，忽略删除。");
            return;
        }
        var result = MessageBox.Show(
            UiText.DeleteConfirm(folder.Name),
            UiText.DeleteTitle, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (result != MessageBoxResult.Yes) return;

        // 功能 4：删除视图前必须把保管库里的文件移回桌面，并恢复旧的隐藏属性条目，
        // 否则文件会留在保管库里失联。
        int restored = _vault?.RestoreFolder(folder) ?? 0;
        _desktopIcons?.RestoreAllItems(new[] { folder });
        if (restored > 0)
            LogService.Info($"删除视图前已还原 {restored} 个条目到桌面。");

        // v1.15.0：InPlace 卡片删掉后再把它的桌面目录「取消隐藏并移除」——
        // 此时目录已空（条目都还原了），删空目录不影响用户数据。
        if (!string.IsNullOrWhiteSpace(folder.BackendDirectory))
            RetireBackendDirectory(folder.BackendDirectory);

        var window = _windows.FirstOrDefault(w => ReferenceEquals(w.Folder, folder));
        if (window is not null)
        {
            _windows.Remove(window);
            window.Dispose();
            // v1.18.0：删掉的卡片不再需要抓取，立刻重推目标表回收它的 GDI 表面。
            UpdateLiveBlurTargets();
        }
        _config.Folders.Remove(folder);
        if (_panel?.OperatingFolder == folder) _panel.HidePanel();
        RebuildWatchers();
        ScheduleSave();
    }

    private void ToggleAllNames()
    {
        if (_config.Locked)
        {
            LogService.Info("大文件夹已锁定，忽略文件夹名字显示切换。");
            return;
        }
        bool allVisible = _config.Folders.Count > 0 && _config.Folders.All(f => f.ShowName);
        foreach (var folder in _config.Folders)
            folder.ShowName = !allVisible;
        _config.ShowNames = !allVisible;
        RefreshAllCards();
        ScheduleSave();
    }

    private void SetAllNameSize(double size)
    {
        if (_config.Locked)
        {
            LogService.Info("大文件夹已锁定，忽略命名大小调整。");
            return;
        }
        size = NameStyle.Clamp(size);
        _config.NameFontSize = size;
        foreach (var folder in _config.Folders) folder.NameFontSize = size;
        RefreshAllCards();
        ScheduleSave();
        LogService.Info($"所有大文件夹命名大小：{size:0}pt");
    }

    /// <summary>功能 5：托盘“显示图标名字”，全局即时生效并持久化。</summary>
    private void ToggleAllItemNames()
    {
        if (_config.Locked)
        {
            LogService.Info("大文件夹已锁定，忽略图标名字切换。");
            return;
        }
        _config.ShowItemNames = !_config.ShowItemNames;
        foreach (var window in _windows)
            window.SetShowItemNames(_config.ShowItemNames);
        ScheduleSave();
        LogService.Info($"大文件夹内图标名字：{(_config.ShowItemNames ? "显示" : "隐藏")}");
    }

    /// <summary>
    /// 功能 6：托盘“锁定所有大文件夹”。锁定期间禁止移动/缩放/重命名/删除/拖入拖出；
    /// 仍允许打开图标、展开查看。状态持久化，重启后保持。
    /// </summary>
    private void ToggleLock()
    {
        _config.Locked = !_config.Locked;
        foreach (var window in _windows)
            window.SetLocked(_config.Locked);
        _panel?.SetLocked(_config.Locked);
        ScheduleSave();
        LogService.Info($"所有大文件夹已{(_config.Locked ? "锁定" : "解锁")}。");
    }

    /// <summary>功能 7：托盘连续滑块调节名字黑色背景透明度；所有卡片即时刷新。</summary>
    private void SetNameBackgroundOpacity(double opacity)
    {
        if (_config.Locked)
        {
            LogService.Info("大文件夹已锁定，忽略文字背景调节。");
            return;
        }
        _config.NameBackgroundOpacity = Math.Clamp(
            double.IsFinite(opacity) ? opacity : 0, 0, 1);
        foreach (var window in _windows)
            window.SetNameBackgroundOpacity(_config.NameBackgroundOpacity);
        ScheduleSave();
    }

    private void SetAllNameFont(string font)
    {
        if (_config.Locked)
        {
            LogService.Info("大文件夹已锁定，忽略命名字体调整。");
            return;
        }
        _config.NameFontFamily = font;
        foreach (var folder in _config.Folders) folder.NameFontFamily = font;
        RefreshAllCards();
        ScheduleSave();
        LogService.Info($"所有大文件夹命名字体：{font}");
    }

    /// <summary>N2：全局黑/白主题，切换后立即刷新所有卡片并持久化。</summary>
    private void SetCardTheme(CardTheme theme)
    {
        _config.CardTheme = theme;
        _theme?.SetCardTheme(theme);
        // 修复 1：卡片在独立 HwndSource 中，收不到 Application.Resources 的变更通知，
        // 必须把新调色板逐张下发；只靠 DynamicResource 会出现“只有新建卡片变色”。
        var palette = _theme?.Palette;
        foreach (var window in _windows)
        {
            if (palette is not null) window.SetTheme(palette);
            else window.RefreshTheme();
            window.ApplyBounds();
        }
        ScheduleSave();
        LogService.Info($"卡片主题切换为：{theme}");
    }

    /// <summary>
    /// v1.18.0：切换表面形式（纯色 / 静态模糊 / 实时模糊）。
    ///
    /// 三种形式是**互斥**的：静态模糊与实时模糊不会同时生效。切换时除了重建调色板，
    /// 还要同步两件与画面无关但必须跟着变的事：
    ///  ① 实时模糊的后台抓帧线程（只有实时形态才跑）；
    ///  ② 卡片窗口的「抓屏排除」（只有实时形态才需要，见 NativeMethods 里的说明）。
    /// </summary>
    private void SetCardStyle(CardStyle style)
    {
        if (_config.CardStyle == style) return;
        _config.CardStyle = style;
        // 先让主题重建调色板（纯色形态会清空玻璃画刷），再逐张下发。
        _theme?.SetCardStyle(style);
        var palette = _theme?.Palette;
        foreach (var window in _windows)
        {
            if (palette is not null) window.SetTheme(palette);
            else window.RefreshTheme();
            // 形式变化会改变卡片是否需要模糊底，重新定位一次最省心（顺带刷新玻璃底面）。
            window.ApplyBounds();
        }

        SyncLiveBlur();
        ScheduleSave();
        LogService.Info($"大文件夹形式切换为：{style}");
    }

    /// <summary>
    /// v1.18.0：纯色形态的底色不透明度（0–1）。
    ///
    /// 走「轻量通道」而不是整套 ApplyTheme：拖动滑块时若每格都重建图标网格，
    /// 九张卡片会明显发滞。这里只换底色画刷——透明度不影响文字、图标与悬停色，
    /// 因此不必重建，也不需要向其它窗口广播 PaletteChanged。
    /// </summary>
    private void SetCardOpacity(double opacity)
    {
        double clamped = AppearanceLimits.ClampCardOpacity(opacity);
        if (Math.Abs(_config.CardOpacity - clamped) < 1e-4) return;
        _config.CardOpacity = clamped;
        _theme?.SetCardOpacity(clamped);
        var palette = _theme?.Palette;
        if (palette is not null)
        {
            foreach (var window in _windows) window.SetCardBackground(palette.Background);
        }
        ScheduleSave();
    }

    /// <summary>
    /// v1.18.0：让实时模糊管线与当前形态保持一致。
    ///
    /// 只在实时形态下启动后台线程并给卡片设置抓屏排除；切走时立刻停线程、
    /// 撤掉排除（否则卡片会从用户的截图/录屏里消失），并让卡片退回静态壁纸底。
    /// </summary>
    private void SyncLiveBlur()
    {
        bool live = _config.CardStyle == CardStyle.LiveBlur;

        foreach (var window in _windows) window.SetCaptureExcluded(live);

        if (live)
        {
            _liveBlur ??= CreateLiveBlurService();
            _liveBlur.SetFps(_config.LiveBlurFps);
            _liveBlur.Start();
            UpdateLiveBlurTargets();
            return;
        }

        _liveBlur?.Stop();
        // 停线程后把卡片上残留的最后一帧丢掉，让它们回到静态壁纸瓦片，
        // 否则切回纯色/静态后画面里还留着一张“实时截图”。
        foreach (var window in _windows) window.SetLiveBlurFrame(null);
    }

    private LiveBlurService CreateLiveBlurService()
    {
        var service = new LiveBlurService();
        service.FrameReady += OnLiveFrameReady;
        return service;
    }

    /// <summary>v1.18.0：后台线程算好一帧（已在 UI 线程回调），交给对应卡片。</summary>
    private void OnLiveFrameReady(string key, System.Windows.Media.Imaging.BitmapSource? frame)
    {
        foreach (var window in _windows)
        {
            if (!string.Equals(window.Folder.Id, key, StringComparison.Ordinal)) continue;
            window.SetLiveBlurFrame(frame);
            return;
        }
    }

    /// <summary>
    /// v1.18.0：把「当前所有卡片在屏幕上的物理矩形」推给抓帧服务。
    /// 卡片移动/缩放后必须重推，否则会糊到卡片旁边去。
    /// </summary>
    private void UpdateLiveBlurTargets()
    {
        if (_liveBlur is null || _config.CardStyle != CardStyle.LiveBlur) return;

        var targets = new List<LiveBlurService.Target>(_windows.Count);
        foreach (var window in _windows)
        {
            if (!window.IsShown) continue;
            var rect = window.GetCardBounds();
            if (rect.Width < 8 || rect.Height < 8) continue;

            double scale = window.DpiScale;
            if (!double.IsFinite(scale) || scale <= 0) scale = 1;

            // 实时形态下模糊半径只当强度用，不承担“关闭模糊”的语义：
            // 半径为 0 时若真的不糊，卡片就会变成一块透明玻璃，实时形态失去意义。
            int blurPx = (int)Math.Round(Math.Max(6, _config.PanelBlurRadius) * scale);
            targets.Add(new LiveBlurService.Target(
                window.Folder.Id,
                (int)Math.Round(rect.X * scale),
                (int)Math.Round(rect.Y * scale),
                (int)Math.Round(rect.Width * scale),
                (int)Math.Round(rect.Height * scale),
                blurPx));
        }
        _liveBlur.SetTargets(targets);
    }

    /// <summary>v1.18.0：卡片位置变化后合并到下一个渲染帧，避免拖动时反复重建目标表。</summary>
    private void OnCardBoundsApplied()
    {
        if (_config.CardStyle != CardStyle.LiveBlur) return;
        if (_liveTargetsPending) return;
        _liveTargetsPending = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _liveTargetsPending = false;
            UpdateLiveBlurTargets();
        }), DispatcherPriority.Render);
    }

    /// <summary>
    /// v1.14.1：系统明暗 / 系统主题色在运行中变化后，把重建好的调色板下发到每张卡片。
    /// 卡片跑在独立 HwndSource 里，收不到 Application.Resources 的变更广播，
    /// 只更新资源会让“跟随系统”看起来毫无反应。
    /// </summary>
    private void PushPaletteToWindows()    {
        var palette = _theme?.Palette;
        if (palette is null) return;
        foreach (var window in _windows) window.SetTheme(palette);
    }

    /// <summary>
    /// v1.9.0（需求 9）：托盘“图标遮罩”切换。
    ///
    /// 遮罩只影响显示（OpacityMask），不动文件、不动布局，
    /// 因此这里逐卡片下发即可，不需要重建窗口、也不需要重排位置。
    /// </summary>
    private void SetIconMask(IconMask mask)
    {
        _config.IconMask = mask;
        foreach (var window in _windows)
            window.SetIconMask(mask);
        _panel?.ApplyIconMask(mask);
        ScheduleSave();
        LogService.Info($"图标遮罩：{IconMaskGeometry.DisplayName(mask)}");
    }

    /// <summary>
    /// v1.10.0：壁纸变了（换图 / 幻灯片下一张 / 动态壁纸开局）。
    ///
    /// 三件事：丢掉壁纸派生的缓存 → 重新取色（自动壁纸取色主题）→ 每张卡片重铺背景。
    /// 缓存里包含“桌面壁纸层截图”与按半径缓存的整屏模糊图，不清就会一直显示旧壁纸。
    /// </summary>
    private void OnWallpaperChanged()
    {
        BackdropService.InvalidateWallpaper();
        // v1.14.0：卡片的玻璃底取自壁纸模糊瓦片，壁纸换了要把瓦片也丢掉；
        // 下面的逐卡片 SetTheme → RefreshGlassBackdrop 会重新取到新瓦片。
        GlassBackdropService.Invalidate();
        // v1.19.0：新壁纸的宽高比可能不同，放置偏移要重新配准；先按旧偏移显示，
        // 校准完成后由 OnWallpaperPlacementChanged 把卡片刷新到正确位置。
        SchedulePlacementCalibration(1.0, resetAttempts: true);
        _theme?.RefreshWallpaperColor();

        // v1.13.6：壁纸取色不更新的根因就在这里——RefreshWallpaperColor 只重算了调色板
        // 并写进 Application.Resources，但卡片是挂在独立 HwndSource 上的 UserControl，
        // 收不到应用级资源的变更通知（见 SetCardTheme 的同一条注释）。
        // 不逐张下发的话，卡片会一直停在旧壁纸的平均色上，直到下次切换主题/重启。
        // 这里复用 SetCardTheme 的下发路径；壁纸变化不改变尺寸，不需要 ApplyBounds。
        var palette = _theme?.Palette;
        if (palette is not null)
        {
            foreach (var window in _windows)
                window.SetTheme(palette);
        }

        if (_panel is { IsVisible: true })
            _panel.RefreshBackdropFromWallpaper();
        // 换壁纸会产生新的解码位图，旧图要等 GC 才走；空闲时顺手整理一次。
        ScheduleMemoryTrim(TimeSpan.FromSeconds(2));
        LogService.Info("壁纸已更新，大文件夹背景与主题取色已同步。");
    }

    // ---------------------------------------------------------------------
    // v1.12.1：内存整理与展开面板回收
    // ---------------------------------------------------------------------

    /// <summary>
    /// 安排一次“空闲内存整理”。多次调用只保留最后一次，避免连续操作时反复触发。
    /// 面板正在展开时不整理——那会把正在渲染的背景位图换出，导致掉帧。
    /// </summary>
    private void ScheduleMemoryTrim(TimeSpan delay)
    {
        _trimTimer ??= new DispatcherTimer(DispatcherPriority.ApplicationIdle, Dispatcher);
        _trimTimer.Stop();
        _trimTimer.Interval = delay;
        _trimTimer.Tick -= OnMemoryTrimTick;
        _trimTimer.Tick += OnMemoryTrimTick;
        _trimTimer.Start();
    }

    private void OnMemoryTrimTick(object? sender, EventArgs e)
    {
        _trimTimer?.Stop();
        if (_panel?.IsOpen == true) return;
        // ContextIdle：等这一轮布局/渲染/保存都结束，再压堆并交还工作集。
        Dispatcher.BeginInvoke(new Action(() => MemoryService.Trim(collect: true)),
            DispatcherPriority.ContextIdle);
    }

    /// <summary>面板显示/隐藏时启停“延迟回收”：隐藏 30 秒后仍没用就关闭它。</summary>
    private void OnPanelVisibilityChanged(ExpandedPanelWindow panel)
    {
        if (panel.IsVisible)
        {
            _panelRecycleTimer?.Stop();
            return;
        }

        // 收起时背景位图与瓦片已经释放，等动画结束做一次整理，内存立刻回落。
        ScheduleMemoryTrim(TimeSpan.FromSeconds(3));

        if (_panelRecycleTimer is null)
        {
            _panelRecycleTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromSeconds(30)
            };
            _panelRecycleTimer.Tick += (_, _) =>
            {
                _panelRecycleTimer?.Stop();
                RecyclePanel();
            };
        }
        _panelRecycleTimer.Stop();
        _panelRecycleTimer.Start();
    }

    /// <summary>
    /// 关闭并丢弃已收起的展开面板。面板含整屏图层、图标瓦片与背景位图，
    /// 对一个只在偶尔展开的程序来说，长期驻留没有收益；下次单击卡片会按需重建（约 100ms）。
    /// </summary>
    private void RecyclePanel()
    {
        var panel = _panel;
        if (panel is null || panel.IsVisible) return;
        _panel = null;
        try { panel.CloseForExit(); }
        catch (Exception ex) { LogService.Warn($"回收展开面板失败：{ex.GetType().Name}"); }
        LogService.Info("展开面板已回收（下次展开时重建）。");
        // 窗口销毁后，WPF 还要跑完一轮 Dispatcher 才会真正断开 HwndSource/渲染目标，
        // 因此延后一点再压堆，否则会“看到”一堆马上就会失效的对象而不去回收。
        ScheduleMemoryTrim(TimeSpan.FromSeconds(2));
    }

    /// <summary>
    /// v1.8.0：托盘“卡片圆角弧度”滑块。0 = 直角，1 = 当前皮肤的标准圆角。
    /// 圆角不改变卡片尺寸，所以只重下色调色板并重绘，不需要重排窗口。
    /// </summary>
    private void SetCornerRadiusScale(double scale)
    {
        _config.CornerRadiusScale = AppearanceLimits.ClampCornerScale(scale);
        _theme?.SetCornerRadiusScale(_config.CornerRadiusScale);
        var palette = _theme?.Palette;
        foreach (var window in _windows)
        {
            if (palette is not null) window.SetTheme(palette);
            // 阴影窗口的圆角遮罩也要跟着改，否则直角卡片下面会留一圈圆角阴影。
            window.ApplyBounds();
        }
        ScheduleSave();
        double radius = AppearanceLimits.StandardCornerRadius * _config.CornerRadiusScale;
        LogService.Info($"卡片圆角：{_config.CornerRadiusScale:P0}（≈{radius:0.#} DIP）");
    }

    /// <summary>
    /// v1.17.0：托盘「大文件夹模糊数值」滑块（0–30 整数）。
    /// 同时作用于卡片磨砂与展开背景；0 = 关闭（卡片退成纯色调玻璃、展开背景为清晰壁纸）。
    /// </summary>
    private void SetPanelBlurRadius(double radius)
    {
        // 滑块已经按整数步进给值，这里再钳一次范围并取整，保证配置里只有 0–30 的整数。
        _config.PanelBlurRadius = Math.Round(AppearanceLimits.ClampBlurRadius(radius));
        // 卡片：只刷玻璃底面（轻量），拖滑块时视觉立刻跟着变。
        foreach (var window in _windows) window.SetBackdropBlur(_config.PanelBlurRadius);
        // 展开背景是整屏图，去抖后再重建；调色板也在这一刻同步一次（新卡片才拿得到新值）。
        _blurApplyTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(90)
        };
        _blurApplyTimer.Stop();
        _blurApplyTimer.Tick -= OnBlurApplyTick;
        _blurApplyTimer.Tick += OnBlurApplyTick;
        _blurApplyTimer.Start();
        ScheduleSave();
        LogService.Info($"模糊数值：{_config.PanelBlurRadius:0} DIP" +
                        (_config.PanelBlurRadius <= BackdropService.BlurThreshold ? "（关闭）" : string.Empty));
    }

    private void OnBlurApplyTick(object? sender, EventArgs e)
    {
        _blurApplyTimer?.Stop();
        // 停手后同步一次调色板：Palette.BackdropBlur 与新卡片都以这里为准。
        _theme?.SetBlurRadius(_config.PanelBlurRadius);
        _panel?.ApplyBlurSettings(_config.PanelBlurRadius);
        // v1.18.0：实时形态的模糊强度也来自这个值，抓取矩形要一起刷新。
        UpdateLiveBlurTargets();
    }

    /// <summary>v1.17.0：关闭/恢复所有动效。只改进程标志，之后新开的动画才按新值走。</summary>
    private void ToggleAnimations()
    {
        _config.DisableAnimations = !_config.DisableAnimations;
        MotionProfile.SetEnabled(!_config.DisableAnimations);
        ScheduleSave();
        LogService.Info($"动效：{(_config.DisableAnimations ? "已关闭" : "正常播放")}");
    }

    /// <summary>N3：托盘“文件夹阴影”开关；逐窗口释放/创建阴影资源。</summary>
    private void ToggleShadow()
    {
        _config.ShowShadow = !_config.ShowShadow;
        foreach (var window in _windows)
            window.SetShadowEnabled(_config.ShowShadow);
        ScheduleSave();
        LogService.Info($"文件夹阴影：{(_config.ShowShadow ? "开" : "关")}");
    }

    private void ToggleStartup()
    {
        if (_startup is null) return;
        _startup.SetEnabled(!_startup.IsEnabled, _executablePath);
        _config.StartWithWindows = _startup.IsEnabled;
        ScheduleSave();
    }

    private void RefreshReferences()
    {
        if (_references is null) return;
        int removed = _references.RemoveInvalidAll(_config.Folders);
        RefreshAllCards();
        RebuildWatchers();
        _panel?.Refresh();
        if (removed > 0) LogService.Info($"手动刷新：移除 {removed} 个失效引用。");
        ScheduleSave();
    }

    private void OnReferencesMayChanged()
    {
        if (_references is null) return;
        int removed = _references.RemoveInvalidAll(_config.Folders);
        RefreshAllCards();
        RebuildWatchers();
        _panel?.Refresh();
        if (removed > 0)
        {
            LogService.Info($"文件监听：移除 {removed} 个失效引用。");
            ScheduleSave();
        }
    }

    private void RefreshWindow(BigFolderModel folder)
    {
        var window = _windows.FirstOrDefault(w => ReferenceEquals(w.Folder, folder));
        if (window is null) return;
        window.Card.Rebuild();
        window.ApplyBounds();
    }

    private void RefreshAllCards()
    {
        foreach (var window in _windows)
        {
            window.Card.Rebuild();
            window.ApplyBounds();
        }
    }

    private void RebuildWatchers()
    {
        _watcher?.Rebuild(_config.Folders);
    }

    private void ScheduleSave()
    {
        if (_exiting) return;
        _saveTimer?.Stop();
        _saveTimer?.Start();
    }

    private void SaveNow()
    {
        // 保存前把绝对坐标转换成工作区相对偏移，满足 Q8 的“相对坐标持久化”。
        foreach (var folder in _config.Folders)
            UpdateRelativePosition(folder);
        _configService?.Save(_config);
    }

    private void OnExplorerRestarted()
    {
        // 卡片是独立顶层工具窗口，不随 Explorer 重启销毁；只刷新图标缓存和托盘。
        LogService.Info("检测到 Explorer 重启：刷新图标缓存，卡片窗口保持。");
        foreach (var folder in _config.Folders)
            foreach (var item in folder.Items)
                item.Icon = null;
        RefreshAllCards();
    }

    private void OnIpcCommand(string command)
    {
        switch (command)
        {
            case "new-folder":
                CreateFolder(selectName: true);
                break;
            case "new-folder-at-cursor":
                CreateFolderAtCursor(selectName: true);
                break;
            case "toggle":
                ToggleCards();
                break;
            case "activate":
                SetCardsVisible(true);
                // v1.13.0：再次双击 exe 时单实例会把命令转发到这里——
                // 对用户来说这就是“又手动启动了一次”，同样给一次托盘提示。
                if (_config.ShowLaunchToast)
                    LaunchToastWindow.ShowToast(() => _tray?.ShowMenuAtCursor());
                break;
            case "expand":
                var first = _config.Folders.FirstOrDefault();
                if (first is not null) OpenPanel(first);
                break;
            case "shutdown":
                ExitApplication();
                break;
        }
    }

    private void ExitApplication()
    {
        if (_exiting) return;
        _exiting = true;
        LogService.Info("开始退出流程。");
        try
        {
            // 托盘菜单里点“退出”时弹出菜单可能仍在收尾：先收起菜单，
            // 再做保管库还原与窗口销毁，避免弹出窗口与卡片窗口在同一轮消息循环里互相打断。
            try { _tray?.CloseMenu(); } catch { }
            // v1.13.0：启动提示可能还挂在托盘上方，先收掉再退出，免得留下一个孤儿窗口。
            LaunchToastWindow.CloseCurrent();
            _saveTimer?.Stop();
            // v1.18.0：先停实时抓帧线程，再拆窗口——否则后台线程可能还在往已销毁的卡片投帧。
            try { _liveBlur?.Stop(); } catch { }
            // 功能 1/4：退出前必须恢复所有桌面可见性，否则文件会在桌面“消失”。
            // 保管库条目全部移回桌面（程序不在时用户仍要看到自己的图标），
            // keepStorage=true 只保留“应收纳”标记，下次启动由 Reconcile 重新收纳；
            // 旧的隐藏属性条目按 keepFlag=true 只恢复属性、保留标记。
            int restored = _vault?.RestoreAll(_config.Folders, keepStorage: true, skipInPlace: true) ?? 0;
            if (restored > 0)
                LogService.Info($"退出前已从保管库还原 {restored} 个条目到桌面。");
            _desktopIcons?.RestoreAllItems(_config.Folders, keepFlag: true);
            // v1.15.2：InPlace 卡片目录必须随退出恢复可见，否则文件被 Hidden|System 藏死。
            ReleaseBackendDirectories();
            SaveNow();
            _interaction?.Dispose();
            _interaction = null;
            if (_displayChangeSubscribed)
            {
                try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
                _displayChangeSubscribed = false;
            }
            _tray?.Dispose();
            _tray = null;
            // v1.10.0：先停取帧，再销毁卡片窗口——否则定时器可能对着已释放的窗口刷新背景。
            _surfaceTimer?.Stop();
            _surfaceTimer = null;
            _wallpaper?.Dispose();
            _wallpaper = null;
            // v1.18.0：后置一次 Dispose，保证线程与 GDI 表面都已释放（Stop 是幂等的）。
            _liveBlur?.Dispose();
            _liveBlur = null;
            _ipc?.Dispose();
            _ipc = null;
            _panel?.CloseForExit();
            _panel = null;
            _snapGuides?.Dispose();
            _snapGuides = null;
            foreach (var window in _windows.ToArray())
                window.Dispose();
            _windows.Clear();
            _watcher?.Dispose();
            _watcher = null;
            _icons?.Dispose();
            _icons = null;
            _theme?.Dispose();
            _theme = null;
            _singleInstance?.Dispose();
            _singleInstance = null;
            if (_oleInitialized)
            {
                NativeMethods.OleUninitialize();
                _oleInitialized = false;
            }
        }
        catch (Exception ex)
        {
            LogService.Error("退出清理时发生异常。", ex);
        }
        finally
        {
            LogService.Info("退出清理完成，正在结束进程。");
            Shutdown(0);
            ScheduleForcedExit();
        }
    }

    /// <summary>
    /// 退出兜底（修复：托盘菜单退出后任务管理器仍能看到残留进程）。
    ///
    /// 背景：WPF 在「从弹出菜单的 Click 里结束消息循环」这类时序下，偶尔会留下一个
    /// 既没有窗口、也没有托盘图标的空壳进程。仅调用 <see cref="Application.Shutdown"/>
    /// 并不能保证进程一定结束（它只负责关调度器，进程还取决于是否有非后台线程存活）。
    ///
    /// 处理：正常路径下进程会在几百毫秒内消失，本看门狗线程随进程一起结束；
    /// 若 3 秒后进程仍然存活，说明消息循环没有干净退出，直接强制结束，
    /// 保证「点退出就真的退出」。此时配置已保存、保管库已还原，不会丢数据。
    /// </summary>
    private static void ScheduleForcedExit()
    {
        try
        {
            var watchdog = new Thread(() =>
            {
                try { Thread.Sleep(3000); }
                catch (ThreadInterruptedException) { return; }

                LogService.Warn("退出兜底：3 秒后进程仍存活，强制结束以避免残留进程。");
                Environment.Exit(0);
            })
            {
                IsBackground = true,
                Name = "DesktopBigFolder.ExitWatchdog"
            };
            watchdog.Start();
        }
        catch (Exception ex)
        {
            LogService.Warn($"启动退出兜底线程失败：{ex.GetType().Name}");
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_exiting)
        {
            _exiting = true;
            try
            {
                _saveTimer?.Stop();
                _trimTimer?.Stop();
                _panelRecycleTimer?.Stop();
                // v1.16.2：共享提示窗是独立 HWND，退出时显式释放。
                Controls.HoverTip.Shutdown();
                // 兜底：即使未走 ExitApplication，也要把保管库条目与隐藏属性恢复，
                // 否则进程结束时用户的桌面文件会“消失”。同样保留收纳标记。
                _vault?.RestoreAll(_config.Folders, keepStorage: true, skipInPlace: true);
                _desktopIcons?.RestoreAllItems(_config.Folders, keepFlag: true);
                // v1.15.2：未走 ExitApplication 的退出路径也要把卡片目录放出来。
                ReleaseBackendDirectories();
                SaveNow();
                _interaction?.Dispose();
                if (_displayChangeSubscribed)
                {
                    try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
                    _displayChangeSubscribed = false;
                }
                _tray?.Dispose();
                _ipc?.Dispose();
                _panel?.CloseForExit();
                _snapGuides?.Dispose();
                foreach (var window in _windows.ToArray()) window.Dispose();
                _watcher?.Dispose();
                _icons?.Dispose();
                _theme?.Dispose();
                _singleInstance?.Dispose();
                if (_oleInitialized)
                {
                    NativeMethods.OleUninitialize();
                    _oleInitialized = false;
                }
            }
            catch (Exception ex)
            {
                LogService.Error("OnExit 清理异常。", ex);
            }
        }
        base.OnExit(e);
    }
}
