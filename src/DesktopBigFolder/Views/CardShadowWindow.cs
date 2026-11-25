// 文件：src\DesktopBigFolder\Views\CardShadowWindow.cs
// 说明：N3 的卡片柔和阴影。阴影放在独立的、鼠标穿透的透明窗口里，
// 而不是扩大卡片窗口本身：这样阴影不会扩大命中区域，也不会干扰 N1 移动和 C1 边缘拉伸。
// 该窗口只在“文件夹阴影”开启时创建，关闭时立即销毁，不保留定时器或重绘循环。
//
// v1.6.0 修复（“阴影看起来像描边”）：
//  1. 旧实现用一个 Background=Transparent + BorderThickness=2 的黑色 Border 当“投影源”，
//     那条 2px 黑边本身会被画出来，卡片四周就出现一圈硬黑线；
//  2. 阴影窗口四周只留 16 DIP，小于 24 的模糊半径，模糊尾部被窗口边缘直接切断，
//     于是柔和的投影变成了一圈有硬边界的深色描边。
// 现在改为：实心黑色圆角矩形做投影源 + DropShadowEffect 产生真正的柔和投影，
// 再用 OpacityMask 把“卡片占据的那块”挖掉——卡片是半透明的，若不挖洞，
// 下方的纯黑阴影会透出来把卡片整体压暗。挖洞后既保留外侧柔和投影，又不改变卡片观感。
// 留白同时加大到 36 DIP，让模糊尾部完整落在窗口内，不再被截断。

using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using DesktopBigFolder.Native;
using DesktopBigFolder.Services;

namespace DesktopBigFolder.Views;

/// <summary>
/// 一个卡片的阴影窗口。使用 WS_EX_TRANSPARENT 让鼠标完全穿透；
/// 使用 WS_EX_LAYERED + UsesPerPixelOpacity 保留圆角外透明区域。
/// </summary>
internal sealed class CardShadowWindow : IDisposable
{
    /// <summary>阴影窗口在卡片四周的留白（DIP）：必须明显大于模糊半径，否则投影会被窗口裁断。</summary>
    private const double Padding = 36;

    /// <summary>模糊半径（DIP）；与留白配合决定投影的柔和程度。</summary>
    private const double BlurRadius = 24;

    /// <summary>投影整体不透明度；过高会显脏，过低则看不出阴影。</summary>
    private const double ShadowOpacity = 0.52;

    private readonly HwndSource _source;
    private readonly Grid _root;
    private readonly Border _blob;

    /// <summary>上一次用于生成遮罩的卡片尺寸与圆角；变化时才重建遮罩，避免每次移动都重算几何。</summary>
    private double _maskWidth;
    private double _maskHeight;
    private double _maskRadius;
    private bool _disposed;

    public CardShadowWindow()
    {
        var parameters = new HwndSourceParameters("DesktopBigFolder.Shadow")
        {
            WindowStyle = unchecked((int)0x80000000) | NativeMethods.WS_VISIBLE | NativeMethods.WS_CLIPSIBLINGS,
            ExtendedWindowStyle = NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_LAYERED |
                                 NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE,
            PositionX = 0,
            PositionY = 0,
            Width = 1,
            Height = 1,
            UsesPerPixelOpacity = true
        };
        _source = new HwndSource(parameters);
        _source.CompositionTarget.BackgroundColor = Colors.Transparent;
        // 与卡片窗口一样把 owner 设为 Progman：阴影置底时不会沉到壁纸/桌面窗口之下。
        NativeMethods.TrySetDesktopOwner(_source.Handle);

        // 投影源：实心黑色圆角矩形。它本身被卡片完全覆盖，只有模糊出来的外沿可见。
        _blob = new Border
        {
            Background = Brushes.Black,
            Margin = new Thickness(Padding),
            CornerRadius = new CornerRadius(16),
            IsHitTestVisible = false,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = BlurRadius,
                ShadowDepth = 0,
                Direction = 270,
                Opacity = ShadowOpacity,
                RenderingBias = RenderingBias.Performance
            }
        };

        // HwndSource 的根视觉没有父容器，直接给 Border 设 Margin 不会被布局系统应用；
        // 用一个 Grid 作为根，让四周留白真正留出来。
        _root = new Grid();
        _root.Children.Add(_blob);
        _source.RootVisual = _root;
        UpdateMask(1, 1, 0);
    }

    public IntPtr Handle => _disposed ? IntPtr.Zero : _source.Handle;

    /// <summary>显示/隐藏阴影窗口；关闭阴影时由 BigFolderWindow 直接 Dispose。</summary>
    public void SetVisible(bool visible)
    {
        if (_disposed || _source.IsDisposed) return;
        NativeMethods.ShowWindow(_source.Handle, visible ? NativeMethods.SW_SHOWNOACTIVATE : NativeMethods.SW_HIDE);
    }

    /// <summary>更新阴影窗口位置；参数均为 DIP，内部按窗口 DPI 转物理像素。</summary>
    public void UpdateBounds(Rect cardRect, double scale, double cornerRadius)
    {
        if (_disposed || _source.IsDisposed) return;
        try
        {
            if (cardRect.Width <= 0 || cardRect.Height <= 0) return;

            cornerRadius = Math.Max(0, cornerRadius);
            UpdateMask(cardRect.Width, cardRect.Height, cornerRadius);

            double totalWidth = cardRect.Width + Padding * 2;
            double totalHeight = cardRect.Height + Padding * 2;
            int x = (int)Math.Round((cardRect.X - Padding) * scale);
            int y = (int)Math.Round((cardRect.Y - Padding) * scale);
            int w = Math.Max(1, (int)Math.Round(totalWidth * scale));
            int h = Math.Max(1, (int)Math.Round(totalHeight * scale));
            NativeMethods.SetWindowPos(_source.Handle, IntPtr.Zero, x, y, w, h,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOZORDER);
        }
        catch (Exception ex)
        {
            LogService.Warn($"阴影窗口定位失败：{ex.GetType().Name}");
        }
    }

    /// <summary>
    /// 重建“挖掉卡片区域”的遮罩：外层矩形减去卡片圆角矩形（EvenOdd 填充规则），
    /// 于是卡片覆盖的那块不画阴影，卡片以外的模糊投影完整保留。
    /// </summary>
    private void UpdateMask(double cardWidth, double cardHeight, double cornerRadius)
    {
        if (Math.Abs(_maskWidth - cardWidth) < 0.01 &&
            Math.Abs(_maskHeight - cardHeight) < 0.01 &&
            Math.Abs(_maskRadius - cornerRadius) < 0.01)
            return;

        _maskWidth = cardWidth;
        _maskHeight = cardHeight;
        _maskRadius = cornerRadius;

        double totalWidth = cardWidth + Padding * 2;
        double totalHeight = cardHeight + Padding * 2;
        _root.Width = totalWidth;
        _root.Height = totalHeight;
        _blob.Width = cardWidth;
        _blob.Height = cardHeight;
        _blob.CornerRadius = new CornerRadius(cornerRadius);

        var geometry = new GeometryGroup { FillRule = FillRule.EvenOdd };
        geometry.Children.Add(new RectangleGeometry(new Rect(0, 0, totalWidth, totalHeight)));
        geometry.Children.Add(new RectangleGeometry(
            new Rect(Padding, Padding, cardWidth, cardHeight), cornerRadius, cornerRadius));

        var mask = new DrawingBrush(new GeometryDrawing(Brushes.White, null, geometry))
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, totalWidth, totalHeight),
            Viewport = new Rect(0, 0, totalWidth, totalHeight),
            Stretch = Stretch.None,
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top,
            TileMode = TileMode.None
        };
        if (mask.CanFreeze) mask.Freeze();
        _root.OpacityMask = mask;
    }

    /// <summary>把阴影放到指定卡片窗口的下方（Z 序紧邻），避免遮挡卡片内容。</summary>
    public void PlaceBehind(IntPtr cardHwnd)
    {
        if (_disposed || _source.IsDisposed || cardHwnd == IntPtr.Zero) return;
        try
        {
            NativeMethods.SetWindowPos(_source.Handle, cardHwnd, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _root.OpacityMask = null;
            _source.RootVisual = null;
            _source.Dispose();
        }
        catch { }
        GC.SuppressFinalize(this);
    }
}
