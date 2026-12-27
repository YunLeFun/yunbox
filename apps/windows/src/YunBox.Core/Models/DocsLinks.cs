namespace YunBox.Core.Models;

public enum DocsPage
{
    QuickStart,
    MacOS,
    Freeze,
    FreezeSyntax,
    FreezeQuickOff,
    AssetTypes,
    AI,
    R2,
    Inspect,
    Changelog,
}

public static class DocsLinks
{
    public const string Site = "https://yunlefun.github.io/yunbox/";
    public const string Repository = "https://github.com/YunLeFun/yunbox";

    public static string Url(this DocsPage page, bool? english = null)
    {
        var isEn = english ?? Strings.IsEnglish;
        var (path, zhFragment, enFragment) = page switch
        {
            DocsPage.QuickStart => ("guide/", null, null),
            DocsPage.MacOS => ("guide/macos", null, null),
            DocsPage.Freeze => ("guide/freeze", null, null),
            DocsPage.FreezeSyntax => ("guide/freeze", "时段写法", "window-syntax"),
            DocsPage.FreezeQuickOff => ("guide/freeze", "快速关闭", "quick-off"),
            DocsPage.AssetTypes => ("guide/macos", "素材类型", "asset-types"),
            DocsPage.AI => ("guide/ai", null, null),
            DocsPage.R2 => ("guide/r2", null, null),
            DocsPage.Inspect => ("inspect", null, null),
            DocsPage.Changelog => ("changelog", null, null),
            _ => ("guide/", null, null),
        };

        var fragment = isEn ? enFragment : zhFragment;
        var baseUrl = $"{Site}{(isEn ? "en/" : "")}{path}";
        return fragment is null ? baseUrl : $"{baseUrl}#{Uri.EscapeDataString(fragment)}";
    }
}
