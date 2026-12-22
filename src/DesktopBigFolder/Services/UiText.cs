// 文件：src\DesktopBigFolder\Services\UiText.cs
// 说明：界面用语的唯一出处（v1.10.0）。程序对外的名词只有一个——“大文件夹”。
//       菜单、提示、对话框里不再出现“文件夹”“卡片”“收纳视图”这些同义词。
//
//       为什么要集中：这些文本原先散落在 TrayIconService 与 App 两处，同一个功能
//       在托盘叫“显示文件夹名字”、在卡片菜单也这么叫，但另有“文件夹阴影”这类
//       混用，用户读起来像是不同的东西。集中之后，自测可以逐条扫描
//       （见 SelfTestRunner 的“用语统一”断言），以后新增文案也不会再退回去。

namespace DesktopBigFolder.Services;

/// <summary>界面文本常量与格式化。只放“用户看得见的字”，不放日志文本。</summary>
internal static class UiText
{
    /// <summary>产品名词。所有界面文本都以它为准。</summary>
    public const string Product = "大文件夹";

    public const string NewFolder = "新建大文件夹";
    public const string ShowFolderName = "显示大文件夹名字";
    public const string ShowItemNames = "显示图标名字";
    public const string LockAll = "锁定所有大文件夹";
    public const string FolderShadow = "大文件夹阴影";

    /// <summary>开关型菜单项：文案固定，靠开关状态表达“当前是否已隐藏”。</summary>
    public const string HideAll = "隐藏所有大文件夹";

    public const string CornerRadius = "大文件夹圆角";

    /// <summary>v1.17.0：一级菜单项，同时控制卡片磨砂与展开背景模糊（0–30，0 = 关闭模糊）。</summary>
    public const string PanelBlurRadius = "大文件夹模糊数值";

    /// <summary>v1.17.0：形状行的标签（以前是“图标遮罩”子菜单）。</summary>
    public const string IconShape = "图标形状";
    public const string ThemeMenu = "大文件夹主题";

    /// <summary>
    /// v1.18.0：表面形式（纯色 / 静态模糊 / 实时模糊）。
    /// 与“大文件夹主题”正交：主题管颜色，形式管材质。
    /// </summary>
    public const string CardStyleMenu = "大文件夹形式";

    /// <summary>v1.18.0：纯色形态的底色不透明度（0–100%），只影响底色。</summary>
    public const string CardOpacity = "大文件夹透明度";

    /// <summary>v1.17.0：关闭所有动效。</summary>
    public const string DisableAnimations = "关闭所有动效";
    public const string NameSizeMenu = "大文件夹名称大小";
    public const string NameFontMenu = "大文件夹名称字体";
    public const string NameBackgroundOpacity = "大文件夹名称背景透明度";

    public const string DeleteTitle = "删除大文件夹";
    public const string RemoveItem = "从大文件夹移除";

    /// <summary>删除确认框正文：明确“只删视图、不动文件”。</summary>
    public static string DeleteConfirm(string name)
        => $"确定删除大文件夹“{name}”吗？\n\n" +
           "大文件夹里的文件会全部移回桌面原位置，不会删除任何文件。";

    /// <summary>文案是否统一（自测用）：不得出现“卡片”，也不得出现裸的“文件夹”。</summary>
    public static bool IsUnifiedWording(string text)
    {
        if (text is null) return true;
        if (text.Contains("卡片", StringComparison.Ordinal)) return false;

        for (int i = 0; i < text.Length; i++)
        {
            if (!text.AsSpan(i).StartsWith("文件夹", StringComparison.Ordinal)) continue;
            // “大文件夹”合法；其余一律视为未统一。
            if (i == 0 || text[i - 1] != '大') return false;
        }
        return true;
    }
}
