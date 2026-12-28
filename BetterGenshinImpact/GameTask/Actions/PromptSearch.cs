using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Observation;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 走近了却没有交互提示时，在原地周围走方形螺旋找：左、前、右、后，越走越长，提示一出现就停。
/// 只按方向键，不转镜头，免得模型看好的方向乱掉。走法参考官方脚本库 PR 3987 的 circleSweepForStatue；
/// 它攀上墙会接着爬，这里攀墙、滑翔、血条变红就停
/// </summary>
internal sealed class PromptSearch(IActionGame game, MovementActions movement)
{
    /// <summary>最多找这么久</summary>
    internal static readonly TimeSpan Longest = TimeSpan.FromSeconds(8);

    /// <summary>最短的一段走多久，大约半米多</summary>
    private const double UnitSeconds = 0.16;

    /// <summary>每走完一段停一下：角色会往前滑，提示也要一会儿才出来</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(240);

    /// <summary>方向，和走几个最短段</summary>
    private static readonly IReadOnlyList<(string Direction, int Units)> Legs =
    [
        ("left", 1), ("forward", 1), ("right", 2), ("back", 2), ("left", 3), ("forward", 3), ("right", 4), ("back", 4)
    ];

    /// <summary>找一圈</summary>
    /// <param name="limit">最多找多久</param>
    /// <param name="guard">看护</param>
    internal async Task<PromptSearchResult> FindAsync(TimeSpan limit, ActionGuard guard)
    {
        var stopwatch = Stopwatch.StartNew();
        var start = game.ReadState();
        var state = start;
        foreach (var (direction, units) in Legs)
        {
            if (GetResult(state) is { } early)
            {
                return early;
            }

            if (stopwatch.Elapsed >= limit)
            {
                break;
            }

            var move = new GameAction { Kind = GameActionKinds.Move, Direction = direction, Seconds = units * UnitSeconds };
            var moved = new GameActionOutcome();
            await movement.MoveAsync(move, state, guard, moved, x => GetDanger(x, start)).ConfigureAwait(false);
            if (moved.StopReason is { } reason && reason != ActionStopReasons.InteractPrompt)
            {
                return new PromptSearchResult(null, reason);
            }

            await guard.DelayAsync(Settle).ConfigureAwait(false);
            state = game.ReadState();
        }

        return GetResult(state) ?? default;

        PromptSearchResult? GetResult(FrameState now) =>
            !now.Scene.IsPlaying() ? new PromptSearchResult(null, ActionStopReasons.SceneChanged)
            : GetDanger(now, start) is { } danger ? new PromptSearchResult(null, danger)
            : now.InteractPrompt is not null ? new PromptSearchResult(now, null)
            : null;
    }

    /// <summary>攀上墙、滑翔或血条变红就不能再走。一开始血条就是红的，是模型看过之后的决定</summary>
    internal static string? GetDanger(FrameState state, FrameState start) =>
        state.Motion is not null ? GuideActions.LeftRoute : state.LowHealth == true && start.LowHealth != true ? GuideActions.LowHealth : null;

    /// <summary>没找到时告诉模型为什么、接着怎么办</summary>
    internal static string Explain(string? stopped) => "没有按交互键：" + stopped switch
    {
        null => "在附近走了一圈，没有出现交互提示。看画面找到目标，用 look_at 对准、走近再试。",
        GuideActions.LeftRoute => "找的时候攀上了墙或滑翔了，已停下。看画面脱身再试。",
        GuideActions.LowHealth => "找的时候血条变红了，已停下。先脱身。",
        _ => "找的时候界面变了，看新画面再决定。"
    };
}

/// <summary>
/// 找提示的结果
/// </summary>
/// <param name="Found">出现提示时的状态，没找到为 null</param>
/// <param name="Stopped">中途停下的原因，走完一圈为 null</param>
internal readonly record struct PromptSearchResult(FrameState? Found, string? Stopped);
