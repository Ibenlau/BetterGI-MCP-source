using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace BetterGenshinImpact.Service.I18n;

/// <summary>
/// 增强版自己的译文，叠在上游译文上面：先查这里，没有再走上游原来的逻辑。上游的 User/I18n/{语言}.json 因此一个字都不用改。
/// 放在子目录里，上游的 I18nSync 只看 User/I18n 这一层，不会把它们当成新语言。
/// </summary>
internal static class I18nOverlay
{
    private static IReadOnlyDictionary<string, string> _translations = new Dictionary<string, string>();

    /// <summary>上游没有繁体译文文件，zh-Hant.json 整份都是我们的，所以不分两处放。</summary>
    internal static string FileName(string language) =>
        string.Equals(language, "zh-Hant", StringComparison.OrdinalIgnoreCase) ? "zh-Hant.json" : Path.Combine("mcp", $"{language}.json");

    /// <summary>切换界面语言时调用。没有这种语言的文件，或者文件坏了，就当作没有叠加。</summary>
    internal static void Load(string i18nDirectory, string language)
    {
        _translations = Read(Path.Combine(i18nDirectory, FileName(language)));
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
