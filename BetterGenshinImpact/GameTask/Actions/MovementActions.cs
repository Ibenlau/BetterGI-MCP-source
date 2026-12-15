using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Observation;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 移动和跳跃
/// </summary>
internal sealed class MovementActions(IActionGame game)
{
    /// <summary>移动方向与对应的按键</summary>
    internal static readonly IReadOnlyDictionary<string, GIActions[]> Directions = new Dictionary<string, GIActions[]>
    {
        ["forward"] = [GIActions.MoveForward],
        ["back"] = [GIActions.MoveBackward],
        ["left"] = [GIActions.MoveLeft],
        ["right"] = [GIActions.MoveRight],
        ["forward_left"] = [GIActions.MoveForward, GIActions.MoveLeft],
        ["forward_right"] = [GIActions.MoveForward, GIActions.MoveRight],
        ["back_left"] = [GIActions.MoveBackward, GIActions.MoveLeft],
        ["back_right"] = [GIActions.MoveBackward, GIActions.MoveRight]
    };

    internal async Task MoveAsync(GameAction action, FrameState before, ActionGuard guard, GameActionOutcome outcome)
    {
        var duration = action.SecondsOr(1);
        var keys = Directions[action.Direction!].Select(game.RequireKey).ToList();
        User32.VK? sprintKey = action.Sprint ? game.RequireKey(GIActions.SprintMouse) : null;
        User32.VK? jumpKey = action.Jump ? game.RequireKey(GIActions.Jump) : null;

        string? reason = null;
        using var early = CancellationTokenSource.CreateLinkedTokenSource(guard.Token);
        var stopwatch = Stopwatch.StartNew();
        Task watching = Task.CompletedTask;
        try
        {
            foreach (var key in keys)
            {
                guard.Hold(key, duration);
            }

            watching = Task.Run(WatchAsync, CancellationToken.None);
            if (sprintKey is { } sprint)
            {
                // 先有方向再冲刺，否则会朝角色面向的方向冲出去
                await Task.Delay(TimeSpan.FromMilliseconds(80), early.Token).ConfigureAwait(false);
                guard.Hold(sprint, duration);
            }

            if (jumpKey is { } jump)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(150), early.Token).ConfigureAwait(false);
                await guard.PressAsync(jump, ActionTools.TapDuration).ConfigureAwait(false);
            }

            var remaining = duration - stopwatch.Elapsed;
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining, early.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (guard.StopReason is null)
        {
            outcome.StopReason = reason;
        }
        finally
        {
            // 只抬起自己按的键：AI 脚本里可能还有别的键在后台按住
            foreach (var key in keys.Select(x => (User32.VK?)x).Concat([sprintKey, jumpKey]).OfType<User32.VK>())
            {
                guard.Release(key);
            }

            outcome.Details["seconds"] = Math.Round(stopwatch.Elapsed.TotalSeconds, 2);
            await early.CancelAsync().ConfigureAwait(false);
            await watching.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        if (reason == ActionStopReasons.InteractPrompt)
        {
            await ReturnToPromptAsync(action.Direction!, guard, outcome).ConfigureAwait(false);
        }

        return;

        // 边走边看，发现不该继续走就停下
        async Task WatchAsync()
        {
            while (!early.IsCancellationRequested)
            {
                var state = game.ReadState();
                // 一开始就不像在操控角色时，是模型看过画面后的决定，不再因为同一个判断停下
                if (state.Scene != before.Scene && !state.Scene.IsPlaying())
                {
                    reason = ActionStopReasons.SceneChanged;
                }
                else if (action.StopAtPrompt && before.InteractPrompt is null && state.InteractPrompt is not null)
                {
                    reason = ActionStopReasons.InteractPrompt;
                }

                if (reason is not null)
                {
                    await early.CancelAsync().ConfigureAwait(false);
                    return;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(80), early.Token).ConfigureAwait(false);
            }
        }
    }

    /// <summary>角色停下前还会滑出一段，可能又离开了交互范围。提示消失时小步退回去</summary>
    private async Task ReturnToPromptAsync(string direction, ActionGuard guard, GameActionOutcome outcome)
    {
        var opposite = direction.Split('_').Select(x => x switch
        {
            "forward" => "back",
            "back" => "forward",
            "left" => "right",
            _ => "left"
        });
        var keys = Directions[string.Join('_', opposite)].Select(game.RequireKey).ToList();
        for (var i = 0; ; i++)
        {
            await guard.DelayAsync(TimeSpan.FromMilliseconds(400)).ConfigureAwait(false);
            var state = game.ReadState();
            outcome.Details["prompt"] = state.InteractPrompt;
            if (state.InteractPrompt is not null || state.Scene != FrameScenes.World || i == 4)
            {
                return;
            }

            try
            {
                foreach (var key in keys)
                {
                    guard.Hold(key, TimeSpan.FromSeconds(1));
                }

                await guard.DelayAsync(TimeSpan.FromMilliseconds(150)).ConfigureAwait(false);
            }
            finally
            {
                foreach (var key in keys)
                {
                    guard.Release(key);
                }
            }
        }
    }

    internal async Task JumpAsync(bool glide, ActionGuard guard)
    {
        var key = game.RequireKey(GIActions.Jump);
        await guard.PressAsync(key, ActionTools.TapDuration).ConfigureAwait(false);
        if (glide)
        {
            await guard.DelayAsync(TimeSpan.FromMilliseconds(350)).ConfigureAwait(false);
            await guard.PressAsync(key, ActionTools.TapDuration).ConfigureAwait(false);
        }
    }
}
