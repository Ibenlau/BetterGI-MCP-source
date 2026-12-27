using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace BetterGenshinImpact.Service.I18n;

/// <summary>
/// 增强版自己的译文，叠在上游译文上面：先查这里，没有再走上游原来的逻辑。上游的 User/I18n/{语言}.json 因此一个字都不用改。
/// 我们只维护英文（mcp/en.json）。放在子目录里，上游的 I18nSync 只看 User/I18n 这一层，不会把它当成新语言。
/// 简体就是原文，繁体由上游用 OpenCC 自动转换，这两种都不叠加；别的语言照用上游的译文，上游没译的显示英文，不显示中文。
/// </summary>
internal static class I18nOverlay
{
    private static IReadOnlyDictionary<string, string> _translations = new Dictionary<string, string>();

    /// <summary>切换界面语言时调用。文件没有或者坏了，就当作没有叠加。</summary>
    internal static void Load(string i18nDirectory, string language)
    {
        _translations = Build(i18nDirectory, language);
    }

    /// <summary>
    /// 只读英文的两份和上游这种语言的那一份。老用户的 User/I18n 里还留着以前的 zh-Hant.json 和 mcp/{ja,ru,it}.json，
    /// 更新时不删 User 里的东西，也不再更新它们，所以不能去读，免得显示过时的译文。
    /// </summary>
    internal static IReadOnlyDictionary<string, string> Build(string i18nDirectory, string language)
    {
        if (language.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            return new Dictionary<string, string>();
        }

        var own = Read(Path.Combine(i18nDirectory, "mcp", "en.json"));
        if (string.Equals(language, "en", StringComparison.OrdinalIgnoreCase))
        {
            return own;
        }

        // 叠加的先查，所以上游这种语言已经译了的不能放进来
        var upstream = Read(Path.Combine(i18nDirectory, $"{language}.json"));
        var english = new Dictionary<string, string>(Read(Path.Combine(i18nDirectory, "en.json")));
        foreach (var (key, text) in own)
        {
            english[key] = text;
        }

        return english.Where(x => !upstream.TryGetValue(x.Key, out var text) || string.IsNullOrWhiteSpace(text)).ToDictionary(x => x.Key, x => x.Value);
    }

    internal static bool TryTranslate(string key, [NotNullWhen(true)] out string? translation)
    {
        return _translations.TryGetValue(key, out translation) && !string.IsNullOrWhiteSpace(translation);
    }

    internal static IReadOnlyDictionary<string, string> Read(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                return JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(filePath, Encoding.UTF8)) ?? [];
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"加载译文 {filePath} 失败：{exception}");
        }

        return new Dictionary<string, string>();
    }
}
