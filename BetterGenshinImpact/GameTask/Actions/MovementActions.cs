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
    /// <summary>走这么久还没贴上墙，就是墙不在前面</summary>
    private static readonly TimeSpan ReachWall = TimeSpan.FromSeconds(3);

    /// <summary>爬墙时每隔这么久看一次有没有往上走</summary>
    private static readonly TimeSpan ClimbCheck = TimeSpan.FromSeconds(1.5);

    /// <summary>被挡住时，离录制的位置超过这么远才掉头。横挪一次约 0.33，差 0.3 就可能还被挡着，所以要两边都试一点</summary>
    private const double ClimbShiftRange = 0.7;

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

    /// <param name="action">动作</param>
    /// <param name="before">动作之前的状态</param>
    /// <param name="guard">看护</param>
    /// <param name="outcome">结果</param>
    /// <param name="stopWhen">边走边看时，还有什么情况要马上停下，返回停下原因</param>
    internal async Task MoveAsync(GameAction action, FrameState before, ActionGuard guard, GameActionOutcome outcome, Func<FrameState, string?>? stopWhen = null)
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
            // 是边走边看的那边让停的，原因在下面写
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

        // 等边走边看的那边也停了才算数：正好走到时间时才看到提示的，也是因为提示停下
        outcome.StopReason = reason;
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
                var state = game.TryReadState();
                // 一开始就不像在操控角色时，是模型看过画面后的决定，不再因为同一个判断停下
                if (state is not null && state.Scene != before.Scene && !state.Scene.IsPlaying())
                {
                    reason = ActionStopReasons.SceneChanged;
                }
                else if (action.StopAtPrompt && before.InteractPrompt is null && state?.InteractPrompt is not null)
                {
                    reason = ActionStopReasons.InteractPrompt;
                }
                else if (state is not null)
                {
                    reason = stopWhen?.Invoke(state);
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

    /// <summary>
    /// 按住前进爬到顶。被梁或屋檐挡住时，在墙上横挪一点再爬：地图追踪走到墙根有误差，常常偏一点。
    /// 一离开攀爬状态就松手，免得从屋顶另一边冲下去；晃了一下又在爬的就接着爬
    /// </summary>
    internal async Task ClimbAsync(GameAction action, ActionGuard guard, GameActionOutcome outcome)
    {
        var limit = action.SecondsOr(60);
        var forward = game.RequireKey(GIActions.MoveForward);
        var clock = Stopwatch.StartNew();
        var reachBy = ReachWall;
        var (isOnWall, side, shifts) = (false, 0, 0);
        var (checkAt, image) = (TimeSpan.Zero, Array.Empty<byte>());
        try
        {
            guard.Hold(forward, limit);
            while (clock.Elapsed < limit)
            {
                await guard.DelayAsync(TimeSpan.FromMilliseconds(80)).ConfigureAwait(false);
                var state = game.ReadState();
                if (!state.Scene.IsPlaying())
                {
                    outcome.StopReason = ActionStopReasons.SceneChanged;
                    return;
                }

                if (state.Motion == FrameMotions.Climb)
                {
                    if (!isOnWall)
                    {
                        (isOnWall, checkAt, image) = (true, clock.Elapsed + ClimbCheck, game.ReadThumbnail());
                    }
                    else if (clock.Elapsed >= checkAt)
                    {
                        var now = game.ReadThumbnail();
                        if (!ActionTools.IsClimbing(image, now))
                        {
                            guard.Release(forward);
                            side = ChooseSide(side);
                            outcome.Details["shifts"] = ++shifts;
                            await HoldSideAsync(side).ConfigureAwait(false);
                            // 横挪时掉下来了，不是爬到顶，要重新贴上墙
                            isOnWall = game.ReadState().Motion == FrameMotions.Climb;
                            reachBy = clock.Elapsed + ReachWall;
                            now = game.ReadThumbnail();
                            guard.Hold(forward, limit);
                        }

                        (checkAt, image) = (clock.Elapsed + ClimbCheck, now);
                    }
                }
                else if (isOnWall)
                {
                    guard.Release(forward);
                    if (!await game.WaitUntilAsync(() => game.ReadState().Motion == FrameMotions.Climb, TimeSpan.FromMilliseconds(500), guard).ConfigureAwait(false))
                    {
                        return;
                    }

                    guard.Hold(forward, limit);
                }
                else if (clock.Elapsed > reachBy)
                {
                    outcome.Fail("往前走了几秒没有贴上墙。看画面爬上去，再从下一步接着跑。");
                    return;
                }
            }

            outcome.Fail($"爬了 {limit.TotalSeconds:0} 秒还没到顶，可能被挡住了。看画面爬上去，再从下一步接着跑。");
        }
        finally
        {
            guard.Release(forward);
            outcome.Details["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 1);
        }

        return;

        // 1 往右，-1 往左
        int ChooseSide(int last)
        {
            var offset = action.Top is { } top && game.ReadPosition(top.Map) is { } at ? GetRightOffset(at, top, action.YawDeg!.Value) : 0;
            outcome.Details["offset"] = Math.Round(offset, 2);
            return last == 0 || Math.Abs(offset) > ClimbShiftRange ? (offset < 0 ? -1 : 1) : last;
        }

        async Task HoldSideAsync(int to)
        {
            var key = game.RequireKey(to > 0 ? GIActions.MoveRight : GIActions.MoveLeft);
            try
            {
                guard.Hold(key, TimeSpan.FromSeconds(1));
                await guard.DelayAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            finally
            {
                guard.Release(key);
            }
        }
    }

    /// <summary>面朝某个方位时，目标在右边多远，负数在左边。游戏坐标 X 向西、Y 向北</summary>
    internal static double GetRightOffset(MapPoint from, MapPoint to, double yawDeg)
    {
        var yaw = yawDeg * Math.PI / 180;
        return -(to.X - from.X) * Math.Cos(yaw) - (to.Y - from.Y) * Math.Sin(yaw);
    }
}
