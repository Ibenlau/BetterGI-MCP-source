using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.Service.Instance;
using Newtonsoft.Json.Linq;
using Vanara.PInvoke;

namespace BetterGenshinImpact.Service.Control;

/// <summary>
/// 控制口的参数只在这里检查一次，后面的代码直接使用。
/// 数值越界时截到允许的范围并附说明；缺少参数、名称不在白名单里、坐标越界时拒绝，因为猜不出本意
/// </summary>
internal static partial class ControlInput
{
    /// <summary>一次最多连着做几步</summary>
    private const int MaxSteps = 12;

    /// <summary>
    /// 脚本常用来等用户继续的键。F12 是急停，不在内；字母、数字会变成游戏操作，也不在内
    /// </summary>
    private static readonly Dictionary<string, User32.VK> ContinueKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["F1"] = User32.VK.VK_F1,
        ["F2"] = User32.VK.VK_F2,
        ["F3"] = User32.VK.VK_F3,
        ["F4"] = User32.VK.VK_F4,
        ["F5"] = User32.VK.VK_F5,
        ["F6"] = User32.VK.VK_F6,
        ["F7"] = User32.VK.VK_F7,
        ["F8"] = User32.VK.VK_F8,
        ["F9"] = User32.VK.VK_F9,
        ["F10"] = User32.VK.VK_F10,
        ["F11"] = User32.VK.VK_F11,
        ["Home"] = User32.VK.VK_HOME,
        ["End"] = User32.VK.VK_END,
        ["Insert"] = User32.VK.VK_INSERT,
        ["Pause"] = User32.VK.VK_PAUSE
    };

    internal static User32.VK? ReadContinueKey(JToken? data)
    {
        var name = Parse<ControlResumeRequest>(data).Key?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        Require(ContinueKeys.TryGetValue(name, out var key), $"不能代按 {name}，只支持 F1–F11、Home、End、Insert、Pause。请让用户自己按。");
        return key;
    }

    internal static GameAction ReadAction(JToken? data) => Check(Parse<GameAction>(data));

    internal static ControlFrameRequest ReadFrame(JToken? data)
    {
        var request = Parse<ControlFrameRequest>(data);
        var notes = new List<string>();
        var region = request.Region?.Select(x => Clamp("region", x, 0, FrameArea.Max, notes)).ToArray();
        Require(region is null || (region.Length == 4 && new FrameArea(region[0], region[1], region[2], region[3]).IsValid),
            $"区域应为 [左, 上, 右, 下]，范围 0–{FrameArea.Max}，边长不小于 {FrameArea.MinSpan}。");
        return request with
        {
            Region = region,
            MaxWidth = Clamp("maxWidth", request.MaxWidth, 320, 1920, notes),
            Frames = Clamp("frames", request.Frames, 1, 9, notes),
            Seconds = request.Frames > 1 ? Clamp("seconds", request.Seconds, 0.1, 10, notes) : 0,
            Notes = notes
        };
    }

    internal static string ReadGroupName(JToken? data)
    {
        var name = Parse<ControlGroupRunRequest>(data).Name;
        Require(!string.IsNullOrWhiteSpace(name), "缺少配置组名称。");
        return name!;
    }

    internal static ControlProjectRunRequest ReadProjectRun(JToken? data)
    {
        var request = Parse<ControlProjectRunRequest>(data);
        var given = (request.Routes is { Length: > 0 } ? 1 : 0) + (request.Script is not null ? 1 : 0) + (request.AiScript is not null ? 1 : 0);
        Require(given == 1, "routes、script、aiScript 要给一个，也只能给一个。");
        Require(request.Routes?.Any(string.IsNullOrWhiteSpace) != true, "routes 里有空的路径。");
        Require(request.FromStep is null || (request.FromStep > 0 && request.AiScript is not null), "fromStep 应为正整数，只能和 aiScript 一起给。");
        return request;
    }

    internal static IReadOnlyList<string> ReadItemNames(JToken? data)
    {
        var names = Parse<ControlInventoryCountRequest>(data).Names?.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        Require(names is { Count: > 0 }, "缺少物品名称。");
        return names!;
    }

    private static T Parse<T>(JToken? data) where T : new() => data is null ? new T() : data.ToObject<T>(InstanceIpcProtocol.Serializer) ?? new T();

    internal static GameAction Check(GameAction action)
    {
        var notes = new List<string>();
        switch (action.Kind)
        {
            case GameActionKinds.Look:
                Require(action.TurnDeg is not null || action.YawDeg is not null || action.PitchDeg is not null, "至少要给 turnDeg、yawDeg、pitchDeg 中的一个。");
                if (action.TurnDeg is not null && action.YawDeg is not null)
                {
                    notes.Add("同时给了 turnDeg 和 yawDeg，只用了 yawDeg。");
                    action = action with { TurnDeg = null };
                }

                action = action with
                {
                    TurnDeg = Wrap("turnDeg", action.TurnDeg, -180, 180, notes),
                    YawDeg = Wrap("yawDeg", action.YawDeg, 0, 360, notes),
                    PitchDeg = Clamp("pitchDeg", action.PitchDeg, -90, 90, notes)
                };
                break;

            case GameActionKinds.LookAt:
            case GameActionKinds.ClickUi:
                RequirePoint(action);
                break;

            case GameActionKinds.Scroll:
                RequirePoint(action);
                Require(action.Direction is "up" or "down", "direction 只能是 up 或 down。");
                action = action with { Clicks = Clamp("clicks", action.Clicks, 1, 30, notes) };
                break;

            case GameActionKinds.AimShot:
                if (action.X is not null || action.Y is not null)
                {
                    RequirePoint(action);
                }

                action = action with { Seconds = Clamp("seconds", action.Seconds, 0.2, 5, notes) };
                break;

            case GameActionKinds.Move:
                Require(action.Direction is not null && MovementActions.Directions.ContainsKey(action.Direction),
                    $"direction 只能是 {string.Join("、", MovementActions.Directions.Keys)}。");
                action = action with { Seconds = Clamp("seconds", action.Seconds, 0.1, 5, notes) };
                break;

            case GameActionKinds.SwitchCharacter:
                Require(action.Slot is >= 1 and <= 4, "slot 应为 1 到 4。");
                break;

            case GameActionKinds.Cast:
                Require(action.Skill is "skill" or "burst", "skill 只能是 skill 或 burst。");
                action = action with { Seconds = Clamp("seconds", action.Seconds, 0.1, 5, notes) };
                break;

            case GameActionKinds.UseSpecial:
                Require(action.Target is "scene" or "gadget", "target 只能是 scene 或 gadget。");
                action = action with { Seconds = Clamp("seconds", action.Seconds, 0.1, 5, notes) };
                break;

            case GameActionKinds.ElementalSight:
            case GameActionKinds.Attack:
            case GameActionKinds.Wait:
                action = action with { Seconds = Clamp("seconds", action.Seconds, 0.1, 5, notes) };
                break;

            case GameActionKinds.Open:
                Require(action.Menu is not null && UiActions.Menus.ContainsKey(action.Menu), $"menu 只能是 {string.Join("、", UiActions.Menus.Keys)}。");
                break;

            case GameActionKinds.SetTime:
                Require(action.Hour is >= 0 and <= 23, "hour 应为 0 到 23。");
                action = action with { Minute = Clamp("minute", action.Minute, 0, 59, notes) };
                break;

            case GameActionKinds.Sequence:
                Require(action.Steps is { Count: > 0 }, "steps 至少要有 1 步。");
                Require(action.Steps!.All(x => x is not null && GameActionKinds.Steps.Contains(x.Kind)), $"每一步只能是 {string.Join("、", GameActionKinds.Steps)}。");
                if (action.Steps!.Count > MaxSteps)
                {
                    notes.Add($"一次最多 {MaxSteps} 步，后面的没有做。");
                }

                action = action with { Steps = action.Steps.Take(MaxSteps).Select(Check).ToList() };
                break;

            case GameActionKinds.FollowGuide:
                action = action with { Seconds = Clamp("seconds", action.Seconds, 5, 30, notes) };
                break;

            case GameActionKinds.Fight:
                action = action with { Seconds = Clamp("seconds", action.Seconds, 5, 30, notes) };
                break;

            case GameActionKinds.Teleport:
                Require(!string.IsNullOrWhiteSpace(action.To), "缺少 to：statue、nearest，或地名、秘境名。");
                break;

            case GameActionKinds.LookAround:
            case GameActionKinds.Jump:
            case GameActionKinds.Drop:
            case GameActionKinds.Interact:
            case GameActionKinds.Back:
                break;

            default:
                throw new ControlException("invalid_request", "不支持的动作。");
        }

        return action with { Notes = notes };
    }

    /// <summary>坐标越界多半是用了像素，截断后会点到别处，所以拒绝</summary>
    private static void RequirePoint(GameAction action)
    {
        Require(action.X is >= 0 and <= FrameArea.Max && action.Y is >= 0 and <= FrameArea.Max,
            $"x、y 应为 0 到 {FrameArea.Max} 的整数，是按比例的坐标，不是像素。");
    }

    private static int Clamp(string name, int value, int min, int max, List<string> notes) => (int)Clamp(name, (double)value, min, max, notes);

    private static int? Clamp(string name, int? value, int min, int max, List<string> notes) => value is { } x ? Clamp(name, x, min, max, notes) : null;

    private static double? Clamp(string name, double? value, double min, double max, List<string> notes) => value is { } x ? Clamp(name, x, min, max, notes) : null;

    private static double Clamp(string name, double value, double min, double max, List<string> notes)
    {
        Require(double.IsFinite(value), $"{name} 应为数字。");
        var result = Math.Clamp(value, min, max);
        if (!result.Equals(value))
        {
            notes.Add($"{name} 应在 {min} 到 {max} 之间，已把 {value} 改成 {result}。");
        }

        return result;
    }

    /// <summary>角度转一圈是同一个方向，越界时换算而不是截断</summary>
    private static double? Wrap(string name, double? value, double min, double max, List<string> notes)
    {
        if (value is not { } degrees || (degrees >= min && degrees <= max))
        {
            return value;
        }

        Require(double.IsFinite(degrees), $"{name} 应为数字。");
        var result = degrees - 360 * Math.Floor((degrees - min) / 360);
        notes.Add($"{name} 已从 {degrees} 换算成同方向的 {result}。");
        return result;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new ControlException("invalid_request", message);
        }
    }
}
