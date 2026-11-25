// 文件：src\DesktopBigFolder\Controls\MenuSwitch.cs
// 说明：菜单项的附加属性（v1.10.0）。把“开关型菜单项”和“单选型菜单项”在视觉上分开：
//       单选 → 整行淡强调色底 + 左侧竖条；开关 → 右侧一枚胶囊开关（开=强调色+白点靠右）。
//
//       为什么不新建两套 MenuItem 子类：菜单项的分发、命令、可勾选逻辑都由 WPF 的
//       MenuItem 负责，继承会让弹出层的 Role/IsHighlighted 判定变得不可控；
//       附加属性只被模板里的触发器读取，对行为零影响。

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DesktopBigFolder.Controls;

/// <summary>标记一个菜单项是“开关”（用胶囊开关表示），而不是“单选”（用选中底 + 竖条表示）。</summary>
public static class MenuSwitch
{
    public static readonly DependencyProperty IsSwitchProperty =
        DependencyProperty.RegisterAttached(
            "IsSwitch", typeof(bool), typeof(MenuSwitch), new PropertyMetadata(false));

    /// <summary>
    /// 开关“开”状态的轨道色。由代码显式下发（不是 DynamicResource）。
    ///
    /// 为什么不用 DynamicResource：菜单在弹出层里渲染，模板触发器里的
    /// DynamicResource 实测不生效——开关会变成“只有白点、没有轨道”，
    /// 用户根本看不出是开还是关。代码下发的普通画刷没有这个问题。
    /// </summary>
    public static readonly DependencyProperty OnBrushProperty =
        DependencyProperty.RegisterAttached(
            "OnBrush", typeof(Brush), typeof(MenuSwitch), new PropertyMetadata(null));

    /// <summary>
    /// 单选项“已选中”的整行底色，同样由代码下发（理由见 <see cref="OnBrushProperty"/>）。
    /// </summary>
    public static readonly DependencyProperty SelectedBrushProperty =
        DependencyProperty.RegisterAttached(
            "SelectedBrush", typeof(Brush), typeof(MenuSwitch), new PropertyMetadata(null));

    public static void SetIsSwitch(DependencyObject element, bool value)
        => element.SetValue(IsSwitchProperty, value);

    public static bool GetIsSwitch(DependencyObject element)
        => (bool)element.GetValue(IsSwitchProperty);

    public static void SetOnBrush(DependencyObject element, Brush? value)
        => element.SetValue(OnBrushProperty, value);

    public static Brush? GetOnBrush(DependencyObject element)
        => (Brush?)element.GetValue(OnBrushProperty);

    public static void SetSelectedBrush(DependencyObject element, Brush? value)
        => element.SetValue(SelectedBrushProperty, value);

    public static Brush? GetSelectedBrush(DependencyObject element)
        => (Brush?)element.GetValue(SelectedBrushProperty);

    /// <summary>
    /// 给整棵菜单补上“开关轨道色 / 选中底色”。
    ///
    /// 菜单是每次打开时新建的，所以统一在建完之后走一遍即可；
    /// 好处是不用在每个创建点重复写两行，新增菜单项也不会漏（漏了就会退回“看不见”的老问题）。
    /// </summary>
    public static void ApplyVisuals(ItemsControl root)
    {
        if (root is null) return;
        var onBrush = Services.ThemeService.MenuAccentBrush();
        var selectedBrush = Services.ThemeService.MenuAccentSoftBrush();

        foreach (var item in root.Items.OfType<MenuItem>())
        {
            if (GetIsSwitch(item)) SetOnBrush(item, onBrush);
            else if (item.IsCheckable) SetSelectedBrush(item, selectedBrush);
            if (item.Items.Count > 0) ApplyVisuals(item);
        }
    }
}
