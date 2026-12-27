using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.AutoTrackPath.Model;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Observation;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 交给 BetterGI 现有功能去做的动作：自动战斗、传送、跑路线
/// </summary>
/// <param name="game">游戏输入</param>
/// <param name="teleports">提瓦特大地图的全部传送点，不给时用 BetterGI 自带的。只有测试会给</param>
internal sealed class TaskActions(IActionGame game, IEnumerable<GiTpPosition>? teleports = null)
{
    /// <summary>自动战斗默认打多久</summary>
    private const double DefaultFightSeconds = 20;

    /// <summary>
    /// 离神像多近才停。有的神像落地就离它 3.6–4.2，说明这么近也站得住；苍风高地落地离它 6，实机没有复活。
    /// 上游回血时朝离神像 5 的点走，差 2 以内就算到，在苍风高地等于没走，所以这里走得更近
    /// </summary>
    private const double StatueRange = 4;

    /// <summary>落地的地方离神像的落点或图标超过它，多半是位置认错了，不能照着走</summary>
    private const double LandingRange = 15;

    /// <summary>跑步每秒大约走多远，取自实机录制</summary>
    private const double RunSpeed = 4.9;

    /// <summary>走一步却只动了这么点，算没走动</summary>
    private const double MinMove = 0.3;

    /// <summary>最多走这么久。加上传送和回血，要短于整个动作的时限</summary>
    private static readonly TimeSpan ApproachLimit = TimeSpan.FromSeconds(12);

    /// <summary>松手后还会滑一小段，等停稳再看位置</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(300);

    /// <summary>同名的传送点最多列出几个</summary>
    private const int MaxOthers = 5;

    private readonly CameraActions _camera = new(game);

    /// <summary>走到神像旁以后等多久回血、复活</summary>
    internal TimeSpan HealTime { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>路线认不出位置而放弃时，结果里的错误码</summary>
    internal const string RouteLost = "route_lost";

    /// <summary>跑路线时每隔这么久看一次有没有进入指定的界面</summary>
    private static readonly TimeSpan WatchInterval = TimeSpan.FromMilliseconds(100);

    internal async Task FightAsync(GameAction action, ActionGuard guard, GameActionOutcome outcome)
    {
        var duration = action.SecondsOr(DefaultFightSeconds);
        var stopwatch = Stopwatch.StartNew();
        await RunAsync(() => game.FightAsync(duration, guard.Token), guard, outcome).ConfigureAwait(false);
        outcome.Details["seconds"] = Math.Round(stopwatch.Elapsed.TotalSeconds, 1);
        if (outcome.StopReason is null)
        {
            // 没到时间就停，是 BetterGI 判断打完了，或转了几圈没找到敌人
            outcome.Details["timeUp"] = stopwatch.Elapsed >= duration;
            // 最后一次检查会按开队伍界面，等画面切回来，免得客户端拿到切换途中的截图
            await game.WaitUntilAsync(() => game.ReadState().Scene.IsPlaying(), TimeSpan.FromSeconds(2), guard).ConfigureAwait(false);
        }
    }

    internal async Task TeleportAsync(GameAction action, ActionGuard guard, GameActionOutcome outcome)
    {
        await RunAsync(async () =>
        {
            var result = await game.TeleportAsync(action.To!, guard.Token).ConfigureAwait(false);
            outcome.Details["to"] = result.To;
            if (result.Others.Count > 0 && action.To is not (TeleportTargets.Statue or TeleportTargets.Nearest))
            {
                // 同名的常有好几个，去的不一定是想去的那个。把名字给出来，才能换个说法指定
                outcome.Details["otherMatches"] = result.Others.Count;
                outcome.Details["others"] = result.Others.Take(MaxOthers).ToList();
            }
        }, guard, outcome).ConfigureAwait(false);
        if (action.To == TeleportTargets.Statue && outcome.StopReason is null)
        {
            await RunAsync(() => ApproachStatueAsync(guard, outcome), guard, outcome).ConfigureAwait(false);
        }
    }

    /// <summary>有的神像落地后还要走近几步才回血、复活。已经传送到了，走不过去只提醒</summary>
    private async Task ApproachStatueAsync(ActionGuard guard, GameActionOutcome outcome)
    {
        double? distance = null;
        try
        {
            // 刚传送过来，不能接着从传送前的位置附近认
            Navigation.Reset();
            distance = await WalkToStatueAsync(guard).ConfigureAwait(false);
        }
        catch (Exception) when (guard.StopReason is null)
        {
            // 没绑按键、截图失败之类，和走不过去一样处理
        }

        if (distance is { } left)
        {
            outcome.Details["statueDistance"] = Math.Round(left, 1);
        }

        if (distance is null or > StatueRange)
        {
            outcome.Warn(distance is null
                ? "已经传送到神像旁，但认不出位置，没有再走近。看画面确认有没有回血、复活，没有就自己走到神像跟前。"
                : "已经传送到神像旁，但没能走到神像跟前。看画面确认有没有回血、复活，没有就自己再走近几步。");
        }
    }

    /// <summary>看一次位置，朝神像走一步，再看</summary>
    /// <returns>最后离神像多远，认不出位置时为 null</returns>
    private async Task<double?> WalkToStatueAsync(ActionGuard guard)
    {
        if (await ReadPositionAsync(guard).ConfigureAwait(false) is not { } at)
        {
            return null;
        }

        var statue = TeleportTargets.GetNearest(
            TeleportTargets.Find(teleports ?? MapLazyAssets.Get().ScenesDic[nameof(MapTypes.Teyvat)].Points, TeleportTargets.Statue), at.X, at.Y);
        var distance = GetDistance(at, statue.X, statue.Y);
        if (Math.Min(distance, GetDistance(at, statue.TranX, statue.TranY)) > LandingRange)
        {
            return null;
        }

        if (distance <= StatueRange)
        {
            // 传送时已经等过回血
            return distance;
        }

        var forward = game.RequireKey(GIActions.MoveForward);
        var clock = Stopwatch.StartNew();
        for (var stuck = 0; distance > StatueRange && stuck < 2 && clock.Elapsed < ApproachLimit && game.ReadState().Scene.IsPlaying();)
        {
            var turn = new GameActionOutcome();
            await _camera.LookAsync(null, GetBearing(at, statue), null, guard, turn).ConfigureAwait(false);
            if (turn.StopReason is not null)
            {
                break;
            }

            // 多走半步，免得停在刚好差一点的地方
            await guard.PressAsync(forward, TimeSpan.FromSeconds(Math.Clamp((distance - StatueRange + 0.5) / RunSpeed, 0.2, 1))).ConfigureAwait(false);
            await guard.DelayAsync(Settle).ConfigureAwait(false);
            if (game.ReadState().Motion == FrameMotions.Climb)
            {
                // 蹭到神像或旁边的墙上了，和上游一样松手下来
                await guard.PressAsync(game.RequireKey(GIActions.Drop), ActionTools.TapDuration).ConfigureAwait(false);
                await guard.DelayAsync(Settle).ConfigureAwait(false);
            }

            if (await ReadPositionAsync(guard).ConfigureAwait(false) is not { } next)
            {
                return null;
            }

            stuck = GetDistance(at, next.X, next.Y) < MinMove ? stuck + 1 : 0;
            at = next;
            distance = GetDistance(at, statue.X, statue.Y);
        }

        await guard.DelayAsync(HealTime).ConfigureAwait(false);
        return distance;
    }

    private async Task<MapPoint?> ReadPositionAsync(ActionGuard guard)
    {
        for (var i = 0; i < 3; i++)
        {
            if (game.ReadPosition(nameof(MapTypes.Teyvat)) is { } at)
            {
                return at;
            }

            await guard.DelayAsync(TimeSpan.FromMilliseconds(150)).ConfigureAwait(false);
        }

        return null;
    }

    private static double GetDistance(MapPoint from, double x, double y) => Math.Sqrt((x - from.X) * (x - from.X) + (y - from.Y) * (y - from.Y));

    /// <summary>从一点看神像的方位，正北为 0，顺时针。游戏坐标 X 向西、Y 向北</summary>
    private static double GetBearing(MapPoint from, GiTpPosition to) => (Math.Atan2(from.X - to.X, to.Y - from.Y) * 180 / Math.PI + 360) % 360;

    internal async Task FollowPathAsync(GameAction action, ActionGuard guard, GameActionOutcome outcome)
    {
        var stopwatch = Stopwatch.StartNew();
        await RunAsync(() => FollowUntilAsync(action, guard, outcome), guard, outcome).ConfigureAwait(false);
        outcome.Details["seconds"] = Math.Round(stopwatch.Elapsed.TotalSeconds, 1);
    }

    /// <summary>
    /// 路上进入指定的界面就停下。剧情要留给后面的步骤：地图追踪自己过剧情时总选最后一项。
    /// 给了时限的，到时间还没走完也停下：地图追踪爬墙时不检查卡死，会在原地顶好几分钟
    /// </summary>
    private async Task FollowUntilAsync(GameAction action, ActionGuard guard, GameActionOutcome outcome)
    {
        var scene = action.Until?.Scene;
        if (scene is null && action.Seconds is null)
        {
            await game.FollowPathAsync(action.File!, guard.Token).ConfigureAwait(false);
            return;
        }

        // 时限只看时钟，不经过截图：截图失败或很慢时，到点照样停
        using var limit = new CancellationTokenSource(action.Seconds is { } seconds ? TimeSpan.FromSeconds(seconds) : Timeout.InfiniteTimeSpan);
        using var early = CancellationTokenSource.CreateLinkedTokenSource(guard.Token, limit.Token);
        var (isReached, isLate, missed) = (false, false, 0);
        var watching = scene is null ? Task.CompletedTask : Task.Run(async () =>
        {
            for (var seen = 0; seen < 2;)
            {
                await Task.Delay(WatchInterval, early.Token).ConfigureAwait(false);
                if (game.TryReadState() is { } state)
                {
                    seen = state.Scene == scene ? seen + 1 : 0;
                }
                else
                {
                    missed++;
                }
            }

            isReached = true;
            await early.CancelAsync().ConfigureAwait(false);
        }, CancellationToken.None);
        try
        {
            await game.FollowPathAsync(action.File!, early.Token).ConfigureAwait(false);
        }
        catch (Exception) when ((isReached || limit.IsCancellationRequested) && guard.StopReason is null)
        {
            // 是上面主动停的，下面写明原因
            isLate = !isReached;
        }
        finally
        {
            await early.CancelAsync().ConfigureAwait(false);
            await watching.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        if (missed > 0)
        {
            outcome.Warn($"路上有 {missed} 次没截到画面，已跳过。");
        }

        if (isReached)
        {
            outcome.Details["stoppedAt"] = scene;
        }
        else if (isLate)
        {
            outcome.Fail($"走了 {action.Seconds:0} 秒还没走完，多半卡在要爬墙的地方。看画面走到这条路线的终点，再从下一步接着跑。");
        }
    }

    /// <summary>现有功能用各种异常表示没做成，原因照实告诉客户端。动作被停止时以看护的原因为准</summary>
    private static async Task RunAsync(Func<Task> run, ActionGuard guard, GameActionOutcome outcome)
    {
        try
        {
            await run().ConfigureAwait(false);
        }
        catch (Exception) when (guard.StopReason is not null)
        {
            throw new OperationCanceledException(guard.Token);
        }
        catch (Exception exception) when (exception is not GameActionRejectedException)
        {
            if (exception is RouteLostException)
            {
                outcome.Details["code"] = RouteLost;
            }

            outcome.Fail(exception.Message);
        }
    }
}
