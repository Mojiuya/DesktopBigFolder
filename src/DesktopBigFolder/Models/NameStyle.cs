// 文件：src\DesktopBigFolder\Models\NameStyle.cs
// 说明：文件夹名字排版口径的唯一来源；菜单、配置、布局和渲染都必须调用这里。
// 边界：配置保存的是“pt（磅）”，WPF FontSize 使用 DIP（1/96 英寸），
// 两者换算固定为 96/72，避免不同入口各自换算导致字号不一致。

namespace DesktopBigFolder.Models;

/// <summary>
/// 大文件夹名字排版常量与换算。
/// F2 硬要求：最大 30pt；下限沿用旧工程的 9pt，步长 1pt。
/// </summary>
public static class NameStyle
{
    /// <summary>允许的最小名字字号（pt）。</summary>
    public const double MinFontSize = 9;

    /// <summary>允许的最大名字字号（pt）。F2：提高到 30pt。</summary>
    public const double MaxFontSize = 30;

    /// <summary>字号步长（pt）。</summary>
    public const double FontSizeStep = 1;

    /// <summary>新建文件夹/默认配置字号（pt）。</summary>
    public const double DefaultFontSize = 13;

    /// <summary>WPF FontSize 使用的 DIP 与 pt 的换算比例。</summary>
    public const double DipsPerPoint = 96.0 / 72.0;

    /// <summary>把用户可见的 pt 字号换算为 WPF 的 DIP 字号。</summary>
    public static double ToDips(double points)
        => Math.Clamp(points, MinFontSize, MaxFontSize) * DipsPerPoint;

    /// <summary>把任意输入钳制到 9..30pt；非法值回退到默认值。</summary>
    public static double Clamp(double points)
        => double.IsFinite(points) ? Math.Clamp(points, MinFontSize, MaxFontSize) : DefaultFontSize;

    /// <summary>
    /// 两处“大文件夹命名大小”菜单共用的选项：9、10、…、30pt。
    /// 统一从此处生成，杜绝单文件夹入口能到 30、托盘入口不能到 30 的不一致。
    /// </summary>
    public static IReadOnlyList<double> FontSizeChoices { get; } = BuildChoices();

    private static IReadOnlyList<double> BuildChoices()
    {
        var list = new List<double>();
        for (double size = MinFontSize; size <= MaxFontSize + 0.001; size += FontSizeStep)
            list.Add(size);
        return list;
    }
}
