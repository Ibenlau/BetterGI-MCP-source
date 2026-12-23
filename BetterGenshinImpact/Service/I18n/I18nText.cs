using System;
using System.Globalization;

namespace BetterGenshinImpact.Service.I18n;

/// <summary>
/// 代码里的界面文字。原文仍是简体中文，也就是翻译表的 Key；界面语言是简体中文时，显示的内容和原来一字不差。
/// 三个方法的第一个参数都要直接写成字符串字面量，tools/i18n-check.mjs 靠它找到 Key。只给我们自己的文字用，不套上游的中文。
/// </summary>
public static class I18nText
{
    /// <summary>翻译一条固定的文字。</summary>
    public static string T(string key) => I18nService.Instance.Translate(key);

    /// <summary>翻译带 {0}、{1} 的文字再填值。译文的占位符坏了就退回中文原文，不让界面因此报错。</summary>
    public static string F(string key, params object?[] args)
    {
        try
        {
            return string.Format(CultureInfo.CurrentCulture, I18nService.Instance.Translate(key), args);
        }
        catch (FormatException)
        {
            return string.Format(CultureInfo.CurrentCulture, key, args);
        }
    }

    /// <summary>
    /// 只登记、不翻译，原样返回。用于要存进配置或参与比较的中文值：值不能变，显示时再用 I18nService.Instance.Translate 翻译。
    /// </summary>
    public static string Key(string key) => key;
}
