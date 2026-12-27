using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// AI 脚本的检查。保存和运行前各查一次：文件可能被手改过
/// </summary>
internal static partial class ControlInput
{
    /// <summary>AI 脚本文件的格式标记</summary>
    internal const string AiScriptFormat = "bettergi-ai-script/1";

    /// <summary>顶层最多几步</summary>
    private const int MaxScriptSteps = 100;

    /// <summary>重复里最多几步</summary>
    private const int MaxRepeatSteps = 20;

    private const int MaxNameLength = 40;

    private const int MaxDescriptionLength = 500;

    private static readonly IReadOnlySet<string> Scenes = new HashSet<string>
    {
        FrameScenes.World, FrameScenes.Domain, FrameScenes.Dialog, FrameScenes.Map, FrameScenes.Menu,
        FrameScenes.Defeated, FrameScenes.Loading, FrameScenes.Unknown
    };

    private static readonly IReadOnlySet<string> DeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    internal static int ReadSnapIndex(JToken? data)
    {
        var index = Parse<ControlAiScriptSnapRequest>(data).Index;
        Require(index >= 0, "index 应为 0 或正整数。");
        return index;
    }

    /// <summary>读取录制的参数。名称以后要用作文件名</summary>
    internal static ControlRecordRequest ReadRecord(JToken? data)
    {
        var request = data is null or { Type: JTokenType.Null } ? new ControlRecordRequest() : Parse<ControlRecordRequest>(data);
        Require(request.Message is not { Length: > 300 }, "message 不超过 300 字。");
        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            CheckAiScriptName(request.Name);
        }

        return request;
    }

    /// <summary>核对 AI 脚本和附带内容的名称，它也是文件名</summary>
    internal static string CheckAiScriptName(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        Require(trimmed.Length is > 0 and <= MaxNameLength, $"名称要有 1 到 {MaxNameLength} 个字。");
        Require(trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !trimmed.EndsWith('.') && !trimmed.StartsWith('.') && !IsDeviceName(trimmed),
            "名称会用作文件名，不能含 \\ / : * ? \" < > | 这些符号，不能以点开头或结尾。");
        return trimmed;
    }

    /// <summary>是不是 CON、NUL 这类留给设备的名称，不能用作文件名。Windows 只看第一个点前面：CON.a 也是设备</summary>
    internal static bool IsDeviceName(string name) => DeviceNames.Contains(name.Split('.')[0].TrimEnd());

    /// <summary>检查整个 AI 脚本，返回可以直接执行的内容和调整说明</summary>
    internal static (ControlAiScript Script, IReadOnlyList<string> Notes) CheckAiScript(ControlAiScript script, AiScriptAssets assets)
    {
        Require(script.Format == AiScriptFormat, $"不认识的脚本格式：{script.Format}。");
        var check = new ScriptCheck(assets);
        var notes = check.Notes;
        var description = script.Description?.Trim();
        if (description is { Length: > MaxDescriptionLength })
        {
            notes.Add($"说明超过 {MaxDescriptionLength} 字，后面的没有保存。");
            description = description[..MaxDescriptionLength];
        }

        var steps = CheckScriptSteps(script.Steps, string.Empty, StepPlace.Top, false, check);
        var unused = assets.Commands.Keys.Where(x => !check.Used.Contains(x)).ToList();
        if (unused.Count > 0)
        {
            notes.Add($"没有用到的指令不会执行，也没有检查里面的步骤：{string.Join("、", unused)}。");
        }

        return (script with { Name = CheckAiScriptName(script.Name), Description = description, GeneratedBy = "ai", Steps = steps }, notes);
    }

    private static List<GameAction> CheckScriptSteps(IReadOnlyList<GameAction>? steps, string prefix, StepPlace place, bool inRepeat, ScriptCheck check)
    {
        var max = place switch
        {
            StepPlace.Repeat => MaxRepeatSteps,
            StepPlace.Command => MaxCommandSteps,
            _ => MaxScriptSteps
        };
        Require(steps is { Count: > 0 }, $"{Where(prefix)}steps 至少要有 1 步。");
        Require(steps!.Count <= max, $"{Where(prefix)}最多 {max} 步，现在有 {steps.Count} 步。重复的段落请用 repeat。");
        check.Total += steps.Count;
        Require(check.Total <= MaxTotalSteps, $"把指令都展开后超过 {MaxTotalSteps} 步。");
        var result = new List<GameAction>();
        double? lastAt = null;
        for (var i = 0; i < steps.Count; i++)
        {
            var id = $"{prefix}{i + 1}";
            var step = steps[i];
            Require(step is not null && GameActionKinds.ScriptSteps.Contains(step.Kind),
                $"第 {id} 步：只能是 {string.Join("、", GameActionKinds.ScriptSteps)}。");
            var stepNotes = new List<string>();
            var checkedStep = CheckScriptStep(step!, id, place, inRepeat, stepNotes, check);
            if (step!.At is { } at)
            {
                Require(place == StepPlace.Top, $"第 {id} 步：repeat 和指令里的步骤不能写 at，每一次的时刻不同。");
                checkedStep = checkedStep with { At = Clamp("at", at, 0, AiScriptPlayer.MaxPathDuration.TotalSeconds, stepNotes) };
                if (checkedStep.At < lastAt)
                {
                    stepNotes.Add($"at 比前面的步骤早，会在前一步做完后立即开始。");
                }

                lastAt = checkedStep.At;
            }

            check.Notes.AddRange(stepNotes.Concat(checkedStep.Notes).Select(x => $"第 {id} 步：{x}"));
            result.Add(checkedStep with { Notes = [] });
        }

        return result;
    }

    private static GameAction CheckScriptStep(GameAction step, string id, StepPlace place, bool inRepeat, List<string> notes, ScriptCheck check)
    {
        switch (step.Kind)
        {
            case GameActionKinds.Hold:
                Require(step.Key is not null && AiScriptPlayer.HoldKeys.ContainsKey(step.Key),
                    $"第 {id} 步：key 只能是 {string.Join("、", AiScriptPlayer.HoldKeys.Keys)}。");
                Require(step.Seconds is not null, $"第 {id} 步：hold 要给 seconds，按住多久后自动抬起。");
                return step with { Seconds = Clamp("seconds", step.Seconds, 0.1, 60, notes) };

            case GameActionKinds.Release:
                Require(step.Key is null || AiScriptPlayer.HoldKeys.ContainsKey(step.Key),
                    $"第 {id} 步：key 只能是 {string.Join("、", AiScriptPlayer.HoldKeys.Keys)}，不给表示全部抬起。");
                return step;

            case GameActionKinds.WaitFor:
                Require(step.Until is not null, $"第 {id} 步：wait_for 要给 until。");
                Require(step.OnTimeout is null or "stop" or "continue", $"第 {id} 步：onTimeout 只能是 stop 或 continue。");
                return step with { Until = CheckCondition(step.Until!, id, check), Seconds = Clamp("seconds", step.Seconds ?? 10, 0.5, 60, notes) };

            case GameActionKinds.Repeat:
                Require(!inRepeat, $"第 {id} 步：repeat 里不能再套 repeat。");
                Require(step.Times is not null, $"第 {id} 步：repeat 要给 times，最多重复几次。");
                return step with
                {
                    Times = Clamp("times", step.Times, 1, 100, notes),
                    Until = step.Until is { } until ? CheckCondition(until, id, check) : null,
                    Steps = CheckScriptSteps(step.Steps, $"{id}.", StepPlace.Repeat, true, check)
                };

            case GameActionKinds.Snap:
                if (step.Label is { Length: > 40 } label)
                {
                    notes.Add("label 超过 40 字，已截短。");
                    return step with { Label = label[..40] };
                }

                return step;

            case GameActionKinds.Wait:
                // 脚本里可以等得比单个动作久，例如等过场
                return step with { Seconds = Clamp("seconds", step.Seconds ?? 1, 0.05, 60, notes) };

            case GameActionKinds.Press:
                Require(step.Key is { Length: 1 } key && char.IsAsciiLetterOrDigit(key[0]), $"第 {id} 步：press 的 key 只能是一个字母或数字。");
                return step with { Seconds = Clamp("seconds", step.Seconds, 0.05, 5, notes) };

            case GameActionKinds.Path:
                Require(step.Until is null or { Scene: not null, Prompt: null, Text: null, Image: null }, $"第 {id} 步：path 的 until 只能给 scene。");
                return step with
                {
                    File = CheckAsset(step.File, ".json", check.Assets.Paths, id, "路线"),
                    Seconds = Clamp("seconds", step.Seconds, 10, 1800, notes),
                    Until = step.Until is { } stop ? CheckCondition(stop, id, check) : null
                };

            case GameActionKinds.Call:
                return ExpandCommand(step, id, inRepeat, check);

            case GameActionKinds.Talk:
                Require(step.Choices is null || (step.Choices.Count <= 50 && step.Choices.All(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 60)),
                    $"第 {id} 步：choices 最多 50 项，每项 1 到 60 字。");
                return step with { Seconds = Clamp("seconds", step.Seconds, 1, 600, notes) };

            case GameActionKinds.Climb:
                Require(step.YawDeg is not null, $"第 {id} 步：climb 要给 yawDeg，写正对着墙的方位。");
                Require((step.Approach ?? []).Concat(step.Leave ?? []).Append(step.Top).All(x => x is null || (Enum.IsDefined(typeof(MapTypes), x.Map ?? string.Empty) && double.IsFinite(x.X) && double.IsFinite(x.Y))),
                    $"第 {id} 步：top、approach 和 leave 里的每一点都要给 map、x、y，map 只能是 {string.Join("、", Enum.GetNames<MapTypes>())}。");
                Require(new[] { step.Approach, step.Leave }.All(x => x is null || (x.Count is > 0 and <= MapPoint.MaxCount && x.All(point => point is not null))), $"第 {id} 步：approach 和 leave 要给 1 到 {MapPoint.MaxCount} 个点。");
                return step with { YawDeg = Wrap("yawDeg", step.YawDeg, 0, 360, notes), Seconds = Clamp("seconds", step.Seconds, 3, 180, notes) };

            case GameActionKinds.FollowGuide:
                // 脚本里可以一次走得比单个动作久；不留图，只看不走没有用
                return step with { LookOnly = false, Seconds = Clamp("seconds", step.Seconds ?? 60, 5, 180, notes) };

            case GameActionKinds.Handoff:
                Require(place == StepPlace.Top, $"第 {id} 步：handoff 只能写在最外层，不能放进 repeat 或指令，否则接不上后面的步骤。");
                Require(!string.IsNullOrWhiteSpace(step.Message) && step.Message.Length <= 300, $"第 {id} 步：handoff 要给 message，写清停下来要做什么，不超过 300 字。");
                return step;

            case GameActionKinds.ClickUi when step.Image is not null:
                return step with
                {
                    Image = CheckAsset(step.Image, ".png", check.Assets.Images, id, "识别图"),
                    Region = CheckImageRegion(step.Region, id),
                    Threshold = Clamp("threshold", step.Threshold, 0.5, 0.99, notes)
                };

            default:
                return Check(step);
        }
    }

    private static AiScriptCondition CheckCondition(AiScriptCondition condition, string id, ScriptCheck check)
    {
        Require(condition.Scene is not null || condition.Prompt is not null || condition.Image is not null || !string.IsNullOrEmpty(condition.Text),
            $"第 {id} 步：until 至少要给 scene、prompt、text、image 中的一个。");
        Require(condition.Scene is null || Scenes.Contains(condition.Scene), $"第 {id} 步：scene 只能是 {string.Join("、", Scenes)}。");
        Require(condition.Text is not { Length: > 30 } && condition.Prompt is not { Length: > 30 }, $"第 {id} 步：要找的文字不超过 30 字。");
        Require(condition.Region is null || condition.Text is not null || condition.Image is not null, $"第 {id} 步：region 是找文字或识别图的范围，要和 text 或 image 一起给。");
        return condition with
        {
            Region = CheckImageRegion(condition.Region, id),
            Image = condition.Image is null ? null : CheckAsset(condition.Image, ".png", check.Assets.Images, id, "识别图"),
            Threshold = Clamp("threshold", condition.Threshold, 0.5, 0.99, check.Notes)
        };
    }

    private static string Where(string prefix) => prefix.Length == 0 ? string.Empty : $"第 {prefix.TrimEnd('.')} 步里：";
}
