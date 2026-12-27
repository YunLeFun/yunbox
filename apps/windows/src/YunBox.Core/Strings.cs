using System.Globalization;

namespace YunBox.Core;

/// <summary>Lightweight bilingual string resolver shared by YunBox.Core and YunBox.Desktop.</summary>
public static class Strings
{
    public static string LanguageSetting { get; set; } = "system";

    public static bool IsEnglish => LanguageSetting switch
    {
        "en-US" or "en" => true,
        "zh-CN" or "zh" => false,
        _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("en", StringComparison.OrdinalIgnoreCase),
    };

    public static string Get(string zh, string en) => IsEnglish ? en : zh;
}
