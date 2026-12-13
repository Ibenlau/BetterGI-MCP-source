using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BetterGenshinImpact.Model;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 把客户端给的路线、脚本和设置核对成可以执行的内容。只认已经安装在 User 目录里的文件
/// </summary>
internal static class ControlRunInput
{
    /// <summary>
    /// 把路线的相对路径拆成调度器使用的文件夹和文件名
    /// </summary>
    /// <param name="root">路线的根目录</param>
    /// <param name="route">相对根目录的路径</param>
    internal static (string Folder, string Name) ResolveRoute(string root, string route)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        // 给绝对路径时 Combine 会丢掉根目录，同样会被下面的前缀检查拦住
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, route));
        if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetExtension(fullPath), ".json", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(fullPath))
        {
            throw new ControlException("script_not_found", $"没有这条路线：{route}");
        }

        return (Path.GetRelativePath(fullRoot, Path.GetDirectoryName(fullPath)!), Path.GetFileName(fullPath));
    }

    /// <summary>
    /// 核对脚本的文件夹名，只能是根目录下的一层文件夹
    /// </summary>
    internal static void EnsureScript(string root, string script)
    {
        if (script is "." or ".." || script.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || !File.Exists(Path.Combine(root, script, "manifest.json")))
        {
            throw new ControlException("script_not_found", $"没有这个脚本：{script}");
        }
    }

    /// <summary>
    /// 合成脚本设置：没给的用脚本声明的默认值，与打开设置界面时的效果一致。没声明过的、类型或选项不对的一律拒绝
    /// </summary>
    internal static ExpandoObject BuildSettings(IReadOnlyList<SettingItem> items, JObject? given)
    {
        var result = new ExpandoObject();
        IDictionary<string, object?> values = result;
        var declared = items.Where(x => x.Type != "separator" && !string.IsNullOrEmpty(x.Name)).ToList();
        foreach (var name in given?.Properties().Select(x => x.Name) ?? [])
        {
            if (declared.All(x => x.Name != name))
            {
                throw Invalid($"脚本没有“{name}”这个设置。可用的设置：{string.Join("、", declared.Select(x => x.Name))}");
            }
        }

        foreach (var item in declared)
        {
            if (given?[item.Name] is { } token)
            {
                values[item.Name] = Convert(item, token);
            }
            else if (GetDefault(item) is { } value)
            {
                values[item.Name] = value;
            }
        }

        return result;
    }

    /// <summary>
    /// 把 UID 换成代号，避免 UID 出现在模型对话和记录文件里
    /// </summary>
    /// <param name="uid">UID，没认出时为 0</param>
    internal static string? ToAccount(int uid)
    {
        return uid <= 0 ? null : System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"genshin-{uid}")))[..12];
    }

    private static object Convert(SettingItem item, JToken token)
    {
        switch (item.Type)
        {
            case "checkbox":
                return token.Type == JTokenType.Boolean ? (bool)token : throw Invalid($"设置“{item.Name}”应为 true 或 false。");

            case "multi-checkbox":
                if (token is not JArray array || array.Any(x => x.Type != JTokenType.String))
                {
                    throw Invalid($"设置“{item.Name}”应为文字数组。");
                }

                var choices = array.Select(x => (string)x!).ToList();
                choices.ForEach(x => EnsureOption(item, x));
                return choices;

            default:
                // 界面上的数字也是按文字存的
                if (token.Type is not (JTokenType.String or JTokenType.Integer or JTokenType.Float))
                {
                    throw Invalid($"设置“{item.Name}”应为文字。");
                }

                var text = token.ToString();
                if (item.Type == "select")
                {
                    EnsureOption(item, text);
                }

                return text;
        }
    }

    private static void EnsureOption(SettingItem item, string value)
    {
        if (item.Options is { } options && !options.Contains(value))
        {
            throw Invalid($"设置“{item.Name}”没有“{value}”这个选项。可选：{string.Join("、", options)}");
        }
    }

    private static object? GetDefault(SettingItem item) => item.Type switch
    {
        "multi-checkbox" => item.Default is JsonElement { ValueKind: JsonValueKind.Array } list ? list.Deserialize<List<string>>() : new List<string>(),
        "checkbox" => bool.TryParse(item.Default?.ToString(), out var value) ? value : null,
        _ => item.Default?.ToString()
    };

    private static ControlException Invalid(string message) => new("invalid_settings", message);
}
