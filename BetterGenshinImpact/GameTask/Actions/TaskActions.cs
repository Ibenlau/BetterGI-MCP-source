using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 交给 BetterGI 现有功能去做的动作：自动战斗、传送、跑路线
/// </summary>
internal sealed class TaskActions(IActionGame game)
{
    /// <summary>自动战斗默认打多久</summary>
    private const double DefaultFightSeconds = 20;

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

    internal Task TeleportAsync(GameAction action, ActionGuard guard, GameActionOutcome outcome)
    {
        return RunAsync(async () =>
        {
            var result = await game.TeleportAsync(action.To!, guard.Token).ConfigureAwait(false);
            outcome.Details["to"] = result.To;
            if (result.OtherMatches > 0 && action.To is not (TeleportTargets.Statue or TeleportTargets.Nearest))
            {
                outcome.Details["otherMatches"] = result.OtherMatches;
            }
        }, guard, outcome);
    }

    internal async Task FollowPathAsync(GameAction action, ActionGuard guard, GameActionOutcome outcome)
    {
        var stopwatch = Stopwatch.StartNew();
        await RunAsync(() => game.FollowPathAsync(action.File!, guard.Token), guard, outcome).ConfigureAwait(false);
        outcome.Details["seconds"] = Math.Round(stopwatch.Elapsed.TotalSeconds, 1);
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
            outcome.Fail(exception.Message);
        }
    }
}
