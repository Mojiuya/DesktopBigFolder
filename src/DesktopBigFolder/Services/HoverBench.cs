// 文件：src\DesktopBigFolder\Services\HoverBench.cs
// 说明：v1.16.2 悬停内存基准（仅 --hover-bench 触发，dev 诊断，不参与产品交互）。
//
//       背景：用户反馈「逐个图标悬停一次，内存慢慢在涨」。卡片是整窗分层的 HwndSource，
//       任何像素变化都会让 WPF 重新合成整张卡片；另外每个图标各自带 ToolTip。
//       到底是谁在涨、涨了会不会回落，必须先量出来再改结构。
//       这里在屏幕外建一张 3×3 的卡片（真实的 IconTile + ThumbnailGroupTile），
//       分三组跑：A 只切高亮、B 只开关提示、C 混跑，逐轮打印内存与句柄。

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DesktopBigFolder.Controls;
using DesktopBigFolder.Models;
using DesktopBigFolder.Native;

namespace DesktopBigFolder.Services;

internal static class HoverBench
{
    

    [DllImport("user32.dll")]
    private static extern int GetGuiResources(IntPtr process, int flags);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    public static int Run(string logPath)
    {
        var lines = new List<string>();
        void Log(string text)
        {
            lines.Add(text);
            LogService.Info("[hover-bench] " + text);
        }

        HwndSource? source = null;
        try
        {
            var metrics = CardMetrics.Calculate(3, 3, new Rect(0, 0, 1920, 1080), false);
            double tileSide = Math.Max(8, metrics.CellSize - metrics.Gap);

            // 屏幕外建窗：位置离开工作区，用户看不到；但仍是真实的
            // WS_EX_LAYERED + UsesPerPixelOpacity 窗口，合成路径与卡片完全一致。
            var parameters = new HwndSourceParameters("DesktopBigFolder.HoverBench")
            {
                WindowStyle = unchecked((int)0x80000000) | NativeMethods.WS_VISIBLE,
                ExtendedWindowStyle = NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_LAYERED,
                PositionX = -6000,
                PositionY = -6000,
                Width = (int)Math.Ceiling(metrics.CardWidth) + 8,
                Height = (int)Math.Ceiling(metrics.CardHeight) + 8,
                UsesPerPixelOpacity = true
            };
            source = new HwndSource(parameters);
            source.CompositionTarget.BackgroundColor = Colors.Transparent;

            var grid = new Grid { ClipToBounds = true };
            for (int i = 0; i < 3; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(metrics.CellSize) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(metrics.CellSize) });
            }

            var tiles = new List<FrameworkElement>();
            for (int i = 0; i < 8; i++)
            {
                var item = new IconReference
                {
                    SourcePath = $"C:\\bench\\icon{i}.lnk",
                    DisplayName = $"基准图标 {i + 1}",
                    Icon = MakeIcon((byte)(40 + i * 24), (byte)(120 - i * 8), (byte)(200 - i * 12))
                };
                var tile = new IconTile(item, tileSide, metrics.IconSize, metrics.CornerRadius)
                {
                    Margin = new Thickness(metrics.Gap / 2)
                };
                Grid.SetRow(tile, i / 3);
                Grid.SetColumn(tile, i % 3);
                grid.Children.Add(tile);
                tiles.Add(tile);
            }

            var thumbIcons = new List<BitmapSource?>();
            for (int i = 0; i < 4; i++)
                thumbIcons.Add(MakeIcon((byte)(200 - i * 30), (byte)(80 + i * 30), (byte)(120 + i * 20)));
            var thumb = new ThumbnailGroupTile(
                thumbIcons, metrics, IconMask.Rounded, Brushes.White, "单击展开全部")
            {
                Margin = new Thickness(metrics.Gap / 2)
            };
            Grid.SetRow(thumb, 2);
            Grid.SetColumn(thumb, 2);
            grid.Children.Add(thumb);
            tiles.Add(thumb);

            var root = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x22, 0x24, 0x2A)),
                CornerRadius = new CornerRadius(metrics.CornerRadius),
                Child = grid,
                Width = metrics.CardWidth,
                Height = metrics.CardHeight
            };
            source.RootVisual = root;
            Pump(3);

            var baseline = TakeSnapshot();
            Log($"窗口 {parameters.Width}×{parameters.Height} px，瓦片 {tileSide:0.##} DIP，共 {tiles.Count} 块");
            Log($"基线 ws={baseline.WorkingSet / 1024}KB priv={baseline.Private / 1024}KB " +
                $"gc={baseline.Gc / 1024}KB handles={baseline.Handles} gdi={baseline.Gdi} user={baseline.User}");

            // ---- A0：只切高亮，且把 ToolTip 摘掉 ----
            // 为什么要先摘掉提示：ToolTipService 在 MouseEnter 时会启动计时器，
            // 不摘的话「重绘」和「提示机制」两种开销混在一起，分不清是谁在涨。
            Log("---- A0 只切高亮（禁用提示）----");
            var tipTexts = tiles.Select(t => t.ToolTip).ToList();
            foreach (var tile in tiles) tile.ToolTip = null;
            Pump(2);
            var beforeA0 = TakeSnapshot();
            for (int round = 1; round <= 30; round++)
            {
                foreach (var tile in tiles)
                {
                    Raise(tile, UIElement.MouseEnterEvent);
                    Pump(1);
                    Raise(tile, UIElement.MouseLeaveEvent);
                    Pump(1);
                }
                if (round % 10 == 0) Report($"A0 r{round}", beforeA0, Log);
            }
            var afterA0 = TakeSnapshot();
            LogDelta("A0 结束", beforeA0, afterA0, Log);

            // ---- A：只切高亮（提示照着真实卡片挂回去）----
            Log("---- A 只切高亮（提示在）----");
            for (int i = 0; i < tiles.Count; i++) tiles[i].ToolTip = tipTexts[i];
            Pump(2);
            var beforeA = TakeSnapshot();
            for (int round = 1; round <= 30; round++)
            {
                foreach (var tile in tiles)
                {
                    Raise(tile, UIElement.MouseEnterEvent);
                    Pump(1);
                    Raise(tile, UIElement.MouseLeaveEvent);
                    Pump(1);
                }
                if (round % 10 == 0) Report($"A r{round}", beforeA, Log);
            }
            var afterA = TakeSnapshot();
            LogDelta("A 结束", beforeA, afterA, Log);

            // A 之后立刻回收一次：只涨不还 → 原生层没释放；回落 → 只是 GC 滞后。
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Pump(2);
            LogDelta("A 后强制 GC", beforeA, TakeSnapshot(), Log);

            // ---- B：只开关提示（每个瓦片一个 ToolTip，模拟 WPF 对每个元素的缓存）----
            Log("---- B 只开关提示 ----");
            var tips = new List<ToolTip>();
            foreach (var tile in tiles)
            {
                tips.Add(new ToolTip
                {
                    Content = (tile as IconTile)?.Item.DisplayName ?? "缩略区",
                    PlacementTarget = tile,
                    Placement = System.Windows.Controls.Primitives.PlacementMode.Right
                });
            }
            for (int round = 1; round <= 6; round++)
            {
                foreach (var tip in tips)
                {
                    tip.IsOpen = true;
                    Pump(1);
                    tip.IsOpen = false;
                    Pump(1);
                }
                var snap = TakeSnapshot();
                Log($"B r{round} ws={snap.WorkingSet / 1024}KB priv={snap.Private / 1024}KB " +
                    $"handles={snap.Handles} gdi={snap.Gdi} user={snap.User}");
            }
            var afterB = TakeSnapshot();
            LogDelta("B 结束", baseline, afterB, Log);

            // ---- D：只用一个共享提示窗（验证「共享提示」能省多少）----
            Log("---- D 共享一个提示窗 ----");
            var beforeD = TakeSnapshot();
            var shared = new ToolTip
            {
                Content = "共享提示",
                Placement = System.Windows.Controls.Primitives.PlacementMode.Right
            };
            for (int round = 1; round <= 2; round++)
            {
                for (int i = 0; i < tiles.Count; i++)
                {
                    shared.PlacementTarget = tiles[i];
                    shared.Content = (tiles[i] as IconTile)?.Item.DisplayName ?? "缩略区";
                    shared.IsOpen = true;
                    Pump(1);
                    shared.IsOpen = false;
                    Pump(1);
                }
            }
            var afterD = TakeSnapshot();
            LogDelta("D 结束（18 次开关，对比 B 的 9 个独立提示）", beforeD, afterD, Log);
            shared.IsOpen = false;

            // ---- E：v1.16.2 的共享提示窗（真实实现）----
            Log("---- E 共享提示窗（HoverTip 实现）----");
            var beforeE = TakeSnapshot();
            for (int round = 1; round <= 2; round++)
            {
                for (int i = 0; i < tiles.Count; i++)
                {
                    HoverTip.ShowImmediate(tiles[i],
                        (tiles[i] as IconTile)?.Item.DisplayName ?? "缩略区");
                    Pump(1);
                    HoverTip.Hide();
                    Pump(1);
                }
            }
            var afterE = TakeSnapshot();
            LogDelta("E 结束（18 次开关，共享 HWND）", beforeE, afterE, Log);

            // ---- C：混跑（真实场景：悬停 + 提示）----
            Log("---- C 混跑 ----");
            for (int round = 1; round <= 10; round++)
            {
                for (int i = 0; i < tiles.Count; i++)
                {
                    Raise(tiles[i], UIElement.MouseEnterEvent);
                    Pump(1);
                    tips[i].IsOpen = true;
                    Pump(1);
                    tips[i].IsOpen = false;
                    Raise(tiles[i], UIElement.MouseLeaveEvent);
                    Pump(1);
                }
                if (round % 5 == 0) Report($"C r{round}", baseline, Log);
            }
            var afterC = TakeSnapshot();
            LogDelta("C 结束", baseline, afterC, Log);

            // ---- 强制回收后还剩多少 ----
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Pump(2);
            var afterGc = TakeSnapshot();
            LogDelta("强制 GC 后", baseline, afterGc, Log);

            Log("结论提示：A 组每 10 轮都在涨且 GC 后不回落 → 整窗合成是主因；" +
                "B 组一次性涨一截后持平 → 是每元素 ToolTip 的固定开销。");
        }
        catch (Exception ex)
        {
            Log($"基准失败：{ex.GetType().Name} {ex.Message}");
            LogService.Error("悬停基准失败。", ex);
            return 1;
        }
        finally
        {
            try { source?.Dispose(); } catch { }
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logPath) ?? ".");
            File.WriteAllLines(logPath, lines, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            LogService.Warn($"写基准日志失败：{ex.GetType().Name}");
        }
        return 0;
    }

    private static void Report(string label, Snapshot baseline, Action<string> log)
    {
        var now = TakeSnapshot();
        log($"{label} ws={now.WorkingSet / 1024}KB (+{(now.WorkingSet - baseline.WorkingSet) / 1024}KB) " +
            $"priv={now.Private / 1024}KB gc={now.Gc / 1024}KB handles={now.Handles} " +
            $"gdi={now.Gdi} user={now.User}");
    }

    private static void LogDelta(string label, Snapshot from, Snapshot to, Action<string> log)
        => log($"{label}：ws {(to.WorkingSet - from.WorkingSet) / 1024}KB，priv {(to.Private - from.Private) / 1024}KB，" +
               $"gc {(to.Gc - from.Gc) / 1024}KB，handles {to.Handles - from.Handles}，" +
               $"gdi {to.Gdi - from.Gdi}，user {to.User - from.User}");

    private static void Raise(UIElement element, RoutedEvent routedEvent)
        => element.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
        {
            RoutedEvent = routedEvent
        });

    /// <summary>把渲染/合成队列跑完：ApplicationIdle 优先级低于 Render，返回时这一帧已提交。</summary>
    private static void Pump(int frames)
    {
        for (int i = 0; i < frames; i++)
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static Snapshot TakeSnapshot()
    {
        var process = Process.GetCurrentProcess();
        process.Refresh();
        IntPtr handle = GetCurrentProcess();
        return new Snapshot(
            process.WorkingSet64,
            process.PrivateMemorySize64,
            GC.GetTotalMemory(false),
            process.HandleCount,
            GetGuiResources(handle, 0),
            GetGuiResources(handle, 1));
    }

    private readonly record struct Snapshot(long WorkingSet, long Private, long Gc, int Handles, int Gdi, int User);

    private static BitmapSource MakeIcon(byte r, byte g, byte b)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            dc.DrawRoundedRectangle(brush, null, new Rect(0, 0, 64, 64), 14, 14);
        }
        var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
