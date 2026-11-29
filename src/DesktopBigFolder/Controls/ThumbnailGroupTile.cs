// 文件：src\DesktopBigFolder\Controls\ThumbnailGroupTile.cs
// 说明：v1.16.1 缩略区瓦片——溢出时右下角那 4 个小图标所在的「一个图标格」。

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopBigFolder.Models;

namespace DesktopBigFolder.Controls;

/// <summary>
/// 缩略区瓦片：把最后 1–4 个小图标当成**一个普通图标**来对待。
///
/// 为什么要单独封成一个控件（v1.16.1）：
/// v1.16.0 只在 4 个小图标外面套了一个 IconSize（56）的小高亮框，
/// 而普通图标的高亮块是整块瓦片（CellSize − Gap ≈ 94）——两者尺寸、圆角、命中区都不一样，
/// 鼠标落在格里但不在那 56×56 正中时完全没有反馈，看起来就是「悬浮没反应」。
/// 现在这个控件自己就是一块和 <see cref="IconTile"/> 同尺寸、同圆角的瓦片：
/// 悬停铺底色、单击展开，整个格子都是有效区域。
/// </summary>
public sealed class ThumbnailGroupTile : Border
{
    /// <summary>当前是否处于悬停态（底色已铺上）。</summary>
    private bool _hovered;

    /// <summary>按下过、还没松手——只有「按下 + 在这块瓦片上松手」才算一次点击。</summary>
    private bool _pressed;

    /// <summary>悬停底色，来自卡片调色板；主题切换时卡片会整块重建并传新值。</summary>
    private readonly Brush _hoverBrush;

    /// <summary>共享提示的文字（“单击展开全部 / 还有 N 个”）。</summary>
    private readonly string? _tipText;

    public ThumbnailGroupTile(
        IReadOnlyList<BitmapSource?> icons,
        CardMetrics metrics,
        IconMask mask,
        Brush hoverBrush,
        string? toolTip)
    {
        int count = icons.Count;
        _hoverBrush = hoverBrush;

        // 与 IconTile 完全同一份几何：一个图标格的可见范围（格子 − 缝隙），
        // 外边距缝隙的一半，让两块瓦片在各自格子里居中且互不粘连。
        double tile = Math.Max(8, metrics.CellSize - metrics.Gap);
        Width = tile;
        Height = tile;
        Margin = new Thickness(metrics.Gap / 2);
        CornerRadius = new CornerRadius(GridLayoutCalculator.TileCornerRadius(metrics.CornerRadius));
        Background = Brushes.Transparent;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Cursor = Cursors.Hand;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        // 卡片用这个标记把「缩略区」排除在整卡拖动之外（见 BigFolderCard.OnCardMoveDown）。
        Tag = "ThumbnailGroup";

        if (!string.IsNullOrEmpty(toolTip))
        {
            // v1.16.2：不再挂 WPF ToolTip（每元素一个弹窗），改由共享 HoverTip 显示。
            _tipText = toolTip!;
        }

        var shape = GridLayoutCalculator.ThumbnailGridShape(count);
        if (shape.Rows > 0 && shape.Columns > 0)
        {
            var layout = GridLayoutCalculator.ThumbnailLayout(
                metrics.IconSize, shape.Rows, shape.Columns, CardMetrics.ThumbnailGap, count);

            var grid = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                // 声明尺寸 = 列/行定义之和：缝隙算在「前一列」里，最后一列只有图标，
                // 这样内容不会比外框宽，圆角不会被裁成直角（v1.14.1 的教训）。
                Width = layout.Width,
                Height = layout.Height
            };
            for (int c = 0; c < shape.Columns; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(c == shape.Columns - 1
                        ? layout.Icon
                        : layout.Icon + CardMetrics.ThumbnailGap)
                });
            for (int r = 0; r < shape.Rows; r++)
                grid.RowDefinitions.Add(new RowDefinition
                {
                    Height = new GridLength(r == shape.Rows - 1
                        ? layout.Icon
                        : layout.Icon + CardMetrics.ThumbnailGap)
                });

            for (int i = 0; i < count; i++)
            {
                if (icons[i] is not { } icon) continue;
                var visual = new IconVisual(layout.Icon);
                visual.SetMask(mask);
                visual.SetIcon(icon);
                visual.HorizontalAlignment = HorizontalAlignment.Left;
                visual.VerticalAlignment = VerticalAlignment.Top;
                Grid.SetRow(visual, i / shape.Columns);
                Grid.SetColumn(visual, i % shape.Columns);
                grid.Children.Add(visual);
            }

            Child = grid;
        }

        MouseEnter += (_, _) =>
        {
            SetHovered(true);
            HoverTip.Schedule(this, _tipText);
        };
        MouseLeave += (_, _) =>
        {
            _pressed = false;
            SetHovered(false);
            HoverTip.Cancel();
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            _pressed = true;
        };
        MouseLeftButtonUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || !_pressed) return;
            _pressed = false;
            e.Handled = true;
            ExpandRequested?.Invoke();
        };
    }

    /// <summary>悬停态。抽成方法是为了让自测能直接验证底色，不必伪造鼠标消息。</summary>
    public void SetHovered(bool hovered)
    {
        if (_hovered == hovered) return;
        _hovered = hovered;
        Background = hovered ? _hoverBrush : Brushes.Transparent;
    }

    /// <summary>当前是否显示悬停底色（自测用）。</summary>
    public bool IsHovered => _hovered;

    /// <summary>单击（按下并在本瓦片内松手）：展开全部。</summary>
    public event Action? ExpandRequested;
}
