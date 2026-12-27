using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Actions;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// AI 经控制口做的一个动作
/// </summary>
/// <param name="Action">动作</param>
/// <param name="From">最早可能从什么时候开始。记录里只有做完的时刻，前面是推算的</param>
/// <param name="PressedAt">大约什么时候按下的</param>
/// <param name="End">做完的时刻，含做完后等画面稳定、截图</param>
/// <param name="IsCompleted">有没有按计划做完。做完不等于生效，生效要看样本</param>
/// <param name="Call">第几次调用。连着做的几步算同一次</param>
/// <param name="IsAfterMove">是连着做的一步，前面还有走动，做的时候站在哪里定不准</param>
internal sealed record AiAction(GameAction Action, double From, double PressedAt, double End, bool IsCompleted, int Call, bool IsAfterMove = false)
{
    internal string Kind => Action.Kind;

    /// <summary>会不会让人离开原地</summary>
    internal bool IsMove => Kind is GameActionKinds.Move or GameActionKinds.Jump or GameActionKinds.Drop or GameActionKinds.FollowGuide
        || (Kind == GameActionKinds.Sequence && Action.Steps?.Any(x => x.Kind is GameActionKinds.Move or GameActionKinds.Jump or GameActionKinds.Drop) == true);

    /// <summary>
    /// 会不会改变镜头的俯仰，读不出改了多少。连着做的没做完时不知道做到哪一步，也算
    /// </summary>
    internal bool ChangesPitch => Kind switch
    {
        GameActionKinds.Look => Action.PitchDeg is not (null or 0),
        GameActionKinds.AimShot => Action.X is not null,
        GameActionKinds.LookAt or GameActionKinds.Fight => true,
        GameActionKinds.Sequence => Action.Steps?.Any(x => x.Kind is GameActionKinds.Look or GameActionKinds.LookAt) == true,
        _ => false
    };
}

/// <summary>
/// 一次录制里 AI 做过的全部动作。没有 AI 参与时什么都没有，整理的结果和以前一样
/// </summary>
internal sealed class AiActionLog
{
    /// <summary>
    /// 两次动作之间，这么久以内算 AI 在想。2026-12-21 实录 413 个动作，间隔的中位数是 7 秒，99% 在 42 秒以内；更久的多半是停下等人，整段都不算
    /// </summary>
    internal const double ThinkSeconds = 45;

    /// <summary>做完最后一个动作后，这么久以内也算它在看</summary>
    private const double AfterSeconds = 2;

    /// <summary>按下之后，等画面稳定、截图、记下来大约要多久</summary>
    private const double SettleSeconds = 0.7;

    private static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>
    {
        [GameActionKinds.ClickUi] = "点界面", [GameActionKinds.Interact] = "按交互键", [GameActionKinds.Fight] = "自动战斗",
        [GameActionKinds.Cast] = "放技能", [GameActionKinds.Attack] = "普通攻击", [GameActionKinds.AimShot] = "瞄准射击",
        [GameActionKinds.UseSpecial] = "用特殊动作或小道具", [GameActionKinds.SetTime] = "调时间"
    };

    /// <summary>有 AI 在操作或在想的时段，已经合并，互不重叠</summary>
    private readonly List<(double From, double To)> _attended = [];

    private readonly List<AiAction> _all = [];

    /// <param name="events">时间线上的事</param>
    internal AiActionLog(IEnumerable<RecordEvent> events)
    {
        var (previous, call) = (0d, 0);
        foreach (var item in events.Where(x => x is { Kind: RecordEvent.McpAction, Action: not null }).OrderBy(x => x.T))
        {
            var from = Math.Max(previous, item.T - GetLongest(item.Action!));
            var action = new AiAction(item.Action!, from, Math.Max(from, item.T - GetLag(item.Action!)), item.T, item.Completed == true, call++);
            _all.AddRange(action is { Kind: GameActionKinds.Sequence, IsCompleted: true } ? Expand(action) : [action]);

            // 第一个动作之前是人在玩，不往前算
            if (_attended.Count > 0 && from - previous <= ThinkSeconds)
            {
                _attended[^1] = _attended[^1] with { To = item.T + AfterSeconds };
            }
            else
            {
                _attended.Add((from, item.T + AfterSeconds));
            }

            previous = item.T;
        }
    }

    /// <summary>有没有 AI 参与</summary>
    internal bool Any => _all.Count > 0;

    /// <summary>全部动作，按先后顺序。连着做的已经拆开；没做完的那几串不拆，因为不知道做到哪一步</summary>
    internal IReadOnlyList<AiAction> All => _all;

    /// <summary>做完了的</summary>
    internal IEnumerable<AiAction> Completed => _all.Where(x => x.IsCompleted);

    /// <summary>这一刻是不是 AI 在操作或在想</summary>
    internal bool IsAttended(double time) => _attended.Any(x => x.From <= time && time <= x.To);

    /// <summary>这段时间里有多少秒没有 AI 在管：多半是人在操作，或在等人</summary>
    internal double GetUnattended(double from, double to) =>
        to - from - _attended.Sum(x => Math.Max(0, Math.Min(to, x.To) - Math.Max(from, x.From)));

    /// <summary>这段时间里 AI 有没有走动。没做完的也走了</summary>
    internal bool IsMoving(double from, double to) => _all.Any(x => x.IsMove && x.PressedAt < to && x.End - SettleSeconds > from);

    /// <summary>这段时间里做完了的动作，按按下的时刻算</summary>
    internal IEnumerable<AiAction> GetCompleted(double from, double to) => Completed.Where(x => x.PressedAt >= from && x.PressedAt < to);

    /// <summary>做了什么，写给接手的看，例如“点界面 3 次、按交互键 1 次”。没有值得说的时为空</summary>
    internal static string Summarize(IEnumerable<AiAction> actions) =>
        string.Join("、", actions.Where(x => Names.ContainsKey(x.Kind)).GroupBy(x => x.Kind).Select(x => $"{Names[x.Key]} {x.Count()} 次"));

    /// <summary>把连着做的拆开，从做完的时刻往前推每一步是什么时候做的</summary>
    private static List<AiAction> Expand(AiAction call)
    {
        var steps = call.Action.Steps ?? [];
        var result = new List<AiAction>();
        var end = call.End - SettleSeconds;
        for (var i = steps.Count - 1; i >= 0; i--)
        {
            var from = Math.Max(call.From, end - GetUsual(steps[i]));
            var step = new AiAction(steps[i], from, from, Math.Max(from, end), true, call.Call);
            step = step with { IsAfterMove = steps.Take(i).Any(x => (step with { Action = x }).IsMove) };
            // 交互要拿提示的变化来对，推算的时刻会差一两秒，所以整串的时间里都找
            result.Insert(0, step.Kind == GameActionKinds.Interact ? step with { From = call.From, End = call.End } : step);
            end = from;
        }

        return result;
    }

    /// <summary>连着做时，一步通常多久</summary>
    private static double GetUsual(GameAction action) => action.Kind switch
    {
        GameActionKinds.Move or GameActionKinds.Wait => action.Seconds ?? 1,
        GameActionKinds.LookAt or GameActionKinds.Interact => 1.5,
        GameActionKinds.Look or GameActionKinds.SwitchCharacter => 0.6,
        _ => (action.Seconds ?? 0) + 0.1
    };

    /// <summary>从按下到记下来通常多久。说不准的从开始算起</summary>
    private static double GetLag(GameAction action) => action.Kind switch
    {
        GameActionKinds.ClickUi => 1.8,
        GameActionKinds.Interact or GameActionKinds.Open or GameActionKinds.Back => 1.4,
        GameActionKinds.Move => (action.Seconds ?? 1) + SettleSeconds,
        GameActionKinds.Cast or GameActionKinds.Attack or GameActionKinds.UseSpecial or GameActionKinds.Jump or GameActionKinds.Drop
            or GameActionKinds.Scroll => (action.Seconds ?? 0) + SettleSeconds,
        _ => double.PositiveInfinity
    };

    /// <summary>最多要做多久</summary>
    private static double GetLongest(GameAction action) => action.Kind switch
    {
        GameActionKinds.Fight => (action.Seconds ?? 20) + 10,
        GameActionKinds.Teleport or GameActionKinds.SetTime => 40,
        GameActionKinds.FollowGuide => (action.Seconds ?? 35) + 5,
        GameActionKinds.Sequence => (action.Steps ?? []).Sum(GetUsual) + 5,
        GameActionKinds.LookAround => 15,
        GameActionKinds.AimShot => (action.Seconds ?? 1.8) + 10,
        GameActionKinds.Look or GameActionKinds.LookAt => 8,
        GameActionKinds.Open or GameActionKinds.Back => 6,
        GameActionKinds.ClickUi => 5,
        GameActionKinds.Interact => 3,
        _ => (action.Seconds ?? 1) + 2.5
    };
}
