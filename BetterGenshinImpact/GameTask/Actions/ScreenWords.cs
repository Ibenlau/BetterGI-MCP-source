using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 在识别出的文字里找词，不看用户选的游戏语言。
/// 中文、日文包含就算；英文、法文、意大利文要整词相同，免得 forge 命中 forget
/// </summary>
internal static class ScreenWords
{
    /// <summary>字母和数字的交界处，连同数量前的乘号，乘号常认成字母 x</summary>
    private static readonly Regex CountBoundary = new(@"(?<=[a-z])x?(?=\d)|(?<=\d)(?=[a-z])", RegexOptions.Compiled);

    /// <summary>按钮左边的图标认成的一两个字母或数字</summary>
    private static readonly Regex Icon = new("^[A-Za-z0-9]{1,2}(?=[^A-Za-z0-9])", RegexOptions.Compiled);

    /// <summary>去掉空格和标点，识别结果里常混入它们</summary>
    internal static string Compact(string text) => new(text.Normalize(NormalizationForm.FormKC).Where(char.IsLetterOrDigit).ToArray());

    /// <summary>
    /// 转成小写、去掉重音，其他符号都换成一个空格，例如 "l'Achat !" 变成 "l achat"。
    /// 数量和词分开，免得 "Wishx10" 连成一个词而漏掉
    /// </summary>
    internal static string ToLatin(string text)
    {
        var builder = new StringBuilder(text.Length);
        // 识字常把“œ”读成“æ”，游戏的法语界面本来不用“æ”
        foreach (var c in text.ToLowerInvariant().Replace("œ", "oe").Replace("æ", "oe").Normalize(NormalizationForm.FormKD))
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(c);
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && builder.Length > 0 && builder[^1] != ' ')
            {
                builder.Append(' ');
            }
        }

        return CountBoundary.Replace(builder.ToString().TrimEnd(), " ");
    }

    /// <summary>找出文字里的第一个词，没有时为 null。中文、日文的词里也会夹着字母，例如“賦LvUP”，大小写常认错，不区分</summary>
    internal static string? Find(string text, IEnumerable<string> words)
    {
        var compact = Compact(text);
        var latin = ToLatin(text);
        return words.FirstOrDefault(word => IsLatin(word) ? ContainsLatin(latin, word) : compact.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 文字是不是某个按钮的名称。按钮左边的圆圈图标可能被认成字母，所以多出两个字以内也算
    /// </summary>
    internal static bool IsButton(string text, IEnumerable<string> names)
    {
        var compact = Compact(text);
        var latin = ToLatin(text).Replace(" ", string.Empty);
        return names.Any(name =>
        {
            var expected = IsLatin(name) ? name.Replace(" ", string.Empty) : name;
            var actual = IsLatin(name) ? latin : compact;
            return actual == expected
                   || (expected.Length > 1 && actual.Length <= expected.Length + 2
                                           && (IsLatin(name) ? actual.EndsWith(expected) : actual.Contains(expected)))
                   // “是”多一个字就成了“不是”“是否”，只许多出图标
                   || IsExactly(text, name);
        });
    }

    /// <summary>整段文字正好是这个名称，只许多出图标认成的字母。“提交订单”不算“提交”</summary>
    internal static bool IsExactly(string text, string name) => Icon.Replace(Compact(text), string.Empty) == name;

    private static bool IsLatin(string word) => word.All(char.IsAscii);

    /// <summary>
    /// 几个词连写时，识别结果可能漏掉中间的空格，所以去掉空格再比一次。
    /// 这时至少有一头要落在词的边上，免得 "top up" 命中 "questo pupazzo"
    /// </summary>
    private static bool ContainsLatin(string text, string word)
    {
        if ($" {text} ".Contains($" {word} "))
        {
            return true;
        }

        if (!word.Contains(' ') || !text.Replace(" ", string.Empty).Contains(word.Replace(" ", string.Empty)))
        {
            return false;
        }

        var letters = word.Replace(" ", " ?");
        return Regex.IsMatch(text, $"(?<![^ ]){letters}|{letters}(?![^ ])");
    }
}
