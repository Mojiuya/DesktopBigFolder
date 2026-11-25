// 文件：src\DesktopBigFolder\Controls\MenuValue.cs
// 说明：菜单项的附加属性（v1.10.0）。子菜单父项右侧显示“当前值”，
//       例如“大文件夹主题  浅色”“大文件夹背景  16 px”。
//
//       解决的问题：父项本身没有勾选态，用户必须点开子菜单才知道当前选的是哪一项；
//       有了这一列，收起状态下也能一眼读到当前设置。

using System.Windows;

namespace DesktopBigFolder.Controls;

/// <summary>子菜单父项右侧的“当前值”文本；为空则不显示。</summary>
public static class MenuValue
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.RegisterAttached(
            "Text", typeof(string), typeof(MenuValue), new PropertyMetadata(string.Empty));

    public static void SetValue(DependencyObject element, string? value)
        => element.SetValue(TextProperty, value ?? string.Empty);

    public static string GetValue(DependencyObject element)
        => (string)element.GetValue(TextProperty);
}
