using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.I18n;

namespace BetterGenshinImpact.GameTask.I18n;

/// <summary>
/// 补官方漏掉的游戏识别文字，放在 GameTask/I18n/mcp/{语言}.json，官方的文本表一个字都不用改。
/// 只在官方没有这一条时才用，官方以后补上了就用官方的
/// </summary>
internal static class GameTextOverlay
{
    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> Tables = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>放补充文字的目录</summary>
    internal static string Folder => Global.Absolute(Path.Combine("GameTask", "I18n", "mcp"));

    /// <param name="service">只补 BetterGI 自己用的那一份，单测另建的不补，才能照官方的文本表检查</param>
    internal static bool TryGet(GameTextService service, string key, string language, [NotNullWhen(true)] out string? value)
    {
        value = null;
        return ReferenceEquals(service, GameTextService.Instance)
               && Tables.GetOrAdd(language, x => I18nOverlay.Read(Path.Combine(Folder, $"{x}.json"))).TryGetValue(key, out value)
               && !string.IsNullOrEmpty(value);
    }
}
