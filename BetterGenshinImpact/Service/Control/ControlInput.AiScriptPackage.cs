using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.Service.Instance;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 脚本包的检查：附带内容的名称、识别图的区域，以及把自定义指令换好参数展开
/// </summary>
internal static partial class ControlInput
{
    /// <summary>一条自定义指令最多几步</summary>
    private const int MaxCommandSteps = 50;

    /// <summary>指令里最多再套几层指令，连自己算一层</summary>
    private const int MaxCommandDepth = 2;

    /// <summary>指令全部展开后，整个脚本最多几步</summary>
    private const int MaxTotalSteps = 500;

    /// <summary>调用指令时，一个参数最多几个字</summary>
    private const int MaxArgLength = 1_000;

    /// <summary>指令里的一段文字，换好参数后最多几个字</summary>
    private const int MaxExpandedText = 10_000;

    /// <summary>指令全部展开后，整个脚本的内容最多多少：每一项算 1，文字再加上字数</summary>
    private const int MaxTotalContent = 500_000;

    /// <summary>一次最多裁几张识别图</summary>
    private const int MaxCrops = 10;

    /// <summary>识别图的边长，0–1000</summary>
    private const int MinCropSpan = 5;

    private const int MaxCropSpan = 400;

    /// <summary>读取要保存的内容。步骤要知道包里有什么才能查，留到保存时</summary>
    internal static (ControlAiScript Script, ControlAiScriptParts Parts) ReadAiScriptSave(JToken? data)
    {
        var script = Parse<ControlAiScript>(data);
        var parts = Parse<ControlAiScriptParts>(data);
        Require(parts.Images is not { Count: > MaxCrops }, $"一次最多裁 {MaxCrops} 张识别图，分几次保存。");
        foreach (var (name, region) in parts.Images ?? [])
        {
            Require(region is { Length: 4 } && region.All(x => x is >= 0 and <= FrameArea.Max)
                                            && region[2] - region[0] is >= MinCropSpan and <= MaxCropSpan && region[3] - region[1] is >= MinCropSpan and <= MaxCropSpan,
                $"识别图“{name}”的区域应为 [左, 上, 右, 下]，范围 0–{FrameArea.Max}，边长 {MinCropSpan} 到 {MaxCropSpan}。");
        }

        foreach (var (name, command) in parts.Commands ?? [])
        {
            Require(command?.Steps is { Count: > 0 }, $"指令“{name}”至少要有 1 步。");
            Require(command!.Params?.All(x => x is not null && ParamName().IsMatch(x)) != false, $"指令“{name}”的参数名只能用文字、数字和下划线。");
        }

        return (script, new ControlAiScriptParts
        {
            Commands = CheckNames(parts.Commands, ".json"),
            Paths = CheckNames(parts.Paths, ".json"),
            Images = CheckNames(parts.Images, ".png")
        });
    }

    private static Dictionary<string, T>? CheckNames<T>(Dictionary<string, T>? items, string extension)
    {
        if (items is null)
        {
            return null;
        }

        var names = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in items)
        {
            var name = CheckAiScriptName(TrimExtension(key, extension));
            Require(names.TryAdd(name, value), $"有两个都叫“{name}”，存下来是同一个文件（不分大小写）。请换个名称。");
        }

        return names;
    }

    /// <summary>名称可以带扩展名写，统一去掉</summary>
    private static string TrimExtension(string name, string extension) =>
        name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? name[..^extension.Length] : name;

    /// <summary>核对步骤里写的名称，只能是包里有的</summary>
    private static string CheckAsset<T>(string? name, string extension, IReadOnlyDictionary<string, T> assets, string id, string what)
    {
        Require(!string.IsNullOrEmpty(name), $"第 {id} 步：要写{what}的名称。");
        name = TrimExtension(name!, extension);
        Require(assets.ContainsKey(name), assets.Count > 0
            ? $"第 {id} 步：没有叫“{name}”的{what}。有的是 {string.Join("、", assets.Keys)}。"
            : $"第 {id} 步：这个脚本没有附带{what}，用不了“{name}”。");
        return name;
    }

    private static int[]? CheckImageRegion(int[]? region, string id)
    {
        Require(region is null || (region.Length == 4 && new FrameArea(region[0], region[1], region[2], region[3]).IsValid),
            $"第 {id} 步：region 应为 [左, 上, 右, 下]，范围 0–{FrameArea.Max}，边长不小于 {FrameArea.MinSpan}。");
        return region;
    }

    /// <summary>给指令换上参数，再和普通步骤一样检查</summary>
    private static GameAction ExpandCommand(GameAction step, string id, bool inRepeat, ScriptCheck check)
    {
        var name = CheckAsset(step.Command, ".json", check.Assets.Commands, id, "指令");
        Require(!check.Calling.Contains(name, StringComparer.OrdinalIgnoreCase), $"第 {id} 步：指令“{name}”调用了自己。");
        Require(check.Calling.Count < MaxCommandDepth, $"第 {id} 步：指令最多套 {MaxCommandDepth} 层。");
        check.Used.Add(name);

        var command = check.Assets.Commands[name];
        var names = command.Params ?? [];
        var args = step.Args ?? [];
        var missing = names.Where(x => args[x] is not JValue { Value: not null }).ToList();
        Require(missing.Count == 0, $"第 {id} 步：指令“{name}”缺少参数 {string.Join("、", missing)}，要给文字或数字。");
        var unknown = args.Properties().Select(x => x.Name).Except(names).ToList();
        Require(unknown.Count == 0, $"第 {id} 步：指令“{name}”没有 {string.Join("、", unknown)} 这个参数。");

        CheckExpandedSize(command.Steps ?? [], args, id, name, check);
        var steps = (JArray)(command.Steps ?? []).DeepClone();
        foreach (var text in steps.Descendants().OfType<JValue>().Where(x => x.Type == JTokenType.String).ToList())
        {
            var value = (string)text.Value!;
            // 整段就是一个参数时保留原来的类型，数字可以用在秒数、坐标里
            var whole = ParamUse().Match(value) is { Success: true } match && match.Length == value.Length ? args[match.Groups[1].Value] : null;
            text.Replace(whole?.DeepClone() ?? ParamUse().Replace(value, x => args[x.Groups[1].Value]?.ToString() ?? x.Value));
        }

        List<GameAction>? actions = null;
        try
        {
            actions = steps.ToObject<List<GameAction>>(InstanceIpcProtocol.Serializer);
        }
        catch (JsonException exception)
        {
            Require(false, $"第 {id} 步：指令“{name}”的步骤格式不正确：{exception.Message}");
        }

        check.Calling.Push(name);
        var expanded = CheckScriptSteps(actions, $"{id}.", StepPlace.Command, inRepeat, check);
        check.Calling.Pop();
        return step with { Command = name, Expanded = expanded };
    }

    /// <summary>
    /// 换参数之前先算好会有多大。包可能是别人给的，几万个 {p} 换上长参数能把内存撑满，所以不能先换再查
    /// </summary>
    private static void CheckExpandedSize(JArray steps, JObject args, string id, string name, ScriptCheck check)
    {
        var lengths = args.Properties().ToDictionary(x => x.Name, x => x.Value.ToString().Length);
        foreach (var (arg, length) in lengths)
        {
            Require(length <= MaxArgLength, $"第 {id} 步：指令“{name}”的参数 {arg} 有 {length} 字，最多 {MaxArgLength} 字。");
        }

        foreach (var token in steps.Descendants())
        {
            check.TotalContent++;
            if (token is JValue { Type: JTokenType.String, Value: string text })
            {
                // 原文也限制长度，要找的参数个数才有上限
                long length = text.Length;
                for (var use = length <= MaxExpandedText ? ParamUse().Match(text) : Match.Empty; use.Success; use = use.NextMatch())
                {
                    length += lengths.TryGetValue(use.Groups[1].Value, out var value) ? value - use.Length : 0;
                }

                Require(length <= MaxExpandedText, $"第 {id} 步：指令“{name}”里有一段文字换好参数后有 {length} 字，最多 {MaxExpandedText} 字。");
                check.TotalContent += length;
            }

            Require(check.TotalContent <= MaxTotalContent, $"第 {id} 步：把指令都展开后内容太多，整个脚本最多 {MaxTotalContent} 字。");
        }
    }

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex ParamUse();

    [GeneratedRegex(@"^\w+$")]
    private static partial Regex ParamName();

    /// <summary>步骤写在哪里。at 和 handoff 只能写在最外层</summary>
    private enum StepPlace
    {
        Top,
        Repeat,
        Command
    }

    /// <summary>检查一个脚本时共用的内容</summary>
    private sealed class ScriptCheck(AiScriptAssets assets)
    {
        internal AiScriptAssets Assets { get; } = assets;

        internal List<string> Notes { get; } = [];

        /// <summary>正在展开的指令，从外到里</summary>
        internal Stack<string> Calling { get; } = [];

        internal HashSet<string> Used { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>连同展开的指令，一共几步</summary>
        internal int Total { get; set; }

        /// <summary>展开的指令一共多少内容</summary>
        internal long TotalContent { get; set; }
    }
}
