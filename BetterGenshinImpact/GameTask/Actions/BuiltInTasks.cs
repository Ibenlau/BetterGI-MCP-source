using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFight.Factory;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.AutoPathing.Model;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.GameTask.AutoTrackPath.Model;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Recording;
using BetterGenshinImpact.Service.Control;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 传送去了哪里
/// </summary>
/// <param name="To">传送点</param>
/// <param name="Others">也符合说法的其他传送点，离去的那个近的在前</param>
internal sealed record TeleportResult(string To, IReadOnlyList<string> Others);

/// <summary>
/// 把 BetterGI 现有的自动战斗、传送和地图追踪当作一个动作来用，做法和用户的设置都不变
/// </summary>
internal static class BuiltInTasks
{
    /// <summary>回血最多等这么久，避免动作超时</summary>
    private const double MaxHealSeconds = 5;

    /// <summary>读地图位置最多试几次</summary>
    private const int MapReadAttempts = 8;

    private static readonly TimeSpan MapReadInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>自动战斗，打完或到时间就停。不拾取掉落物</summary>
    internal static Task FightAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        return RunAsync(() =>
        {
            var config = BgiHost.Config.AutoFightConfig;
            var (path, _) = AutoFightParam.ResolveStrategyPath(string.IsNullOrEmpty(config.StrategyName) ? "根据队伍自动选择" : config.StrategyName);
            if (path != AutoFightParam.ComboStrategyName && !Directory.Exists(path) && !File.Exists(path))
            {
                throw new FileNotFoundException($"找不到战斗策略“{config.StrategyName}”，请让用户在 BetterGI 的自动战斗设置里重新选一个。");
            }

            // 回放录制的脚本时，和路线里的战斗一样只用录制时出手的角色，这时策略会换掉
            return RecordedFighters.FightAsync(path, strategy =>
            {
                var param = new AutoFightParam(strategy, config)
                {
                    Timeout = (int)Math.Ceiling(duration.TotalSeconds),
                    FightFinishDetectEnabled = true,
                    // 战后拾取可能比打架还久，留给模型自己决定
                    PickDropsAfterFightEnabled = false,
                    KazuhaPickupEnabled = false
                };
                return CombatTaskFactoryProvider.GetFactory(strategy).CreateTask(param).Start(cancellationToken);
            }, cancellationToken);
        }, cancellationToken);
    }

    /// <summary>传送到符合说法的传送点中最近的一个</summary>
    /// <param name="to">去哪里</param>
    /// <param name="chosen">选定传送点、还没动身时调用</param>
    /// <param name="cancellationToken">取消令牌</param>
    internal static async Task TeleportAsync(string to, Action<TeleportResult> chosen, CancellationToken cancellationToken)
    {
        const string mapName = nameof(MapTypes.Teyvat);
        var points = TeleportTargets.Find(MapLazyAssets.Get().ScenesDic[mapName].Points, to);
        if (points.Count == 0)
        {
            throw new GameActionRejectedException("not_found", $"没有叫“{to}”的传送点，没有传送。可以换个说法，例如地区名或秘境名，或自己打开地图找。");
        }

        await RunAsync(async () =>
        {
            var task = new TpTask(cancellationToken);
            // 地图打开时正中就是角色的位置
            await task.CheckInBigMapUi();
            var center = await ReadMapCenterAsync(task, mapName, cancellationToken);
            var target = TeleportTargets.GetNearest(points, center.X, center.Y);
            chosen(new TeleportResult(TeleportTargets.Describe(target), TeleportTargets.DescribeOthers(points, target)));
            await task.Tp(target.X, target.Y, mapName);
            if (to == TeleportTargets.Statue)
            {
                var seconds = Math.Min(BgiHost.Config.TpConfig.HpRestoreDuration, MaxHealSeconds);
                await Task.Delay(TimeSpan.FromSeconds(seconds), cancellationToken);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>跑一条路线，和在“地图追踪”里运行一样，按用户的设置换队伍、回血和拾取。没走完时抛出异常</summary>
    internal static Task FollowPathAsync(string file, CancellationToken cancellationToken)
    {
        return RunAsync(async () =>
        {
            var path = PathingTask.BuildFromFilePath(file)
                       ?? throw new InvalidOperationException("这条路线要更新版本的 BetterGI 才能跑。");
            var executor = new PathExecutor(cancellationToken);
            if (!executor.PartyConfig.Enabled || executor.PartyConfig.AutoPickEnabled)
            {
                TaskTriggerDispatcher.InstanceNullable()?.AddTrigger("AutoPick");
            }

            try
            {
                await executor.Pathing(path);
            }
            catch (RetryException) when (executor.Route.IsMapClosed)
            {
                // 走之前先复活了全队，要去神像回血时发现开不了大地图。原因由下一行说
            }

            executor.Route.EnsureFinished(executor.SuccessEnd);
        }, cancellationToken);
    }

    /// <summary>地图淡入时刚认出来，下一帧又可能认不出，所以多试几次</summary>
    private static async Task<Point2f> ReadMapCenterAsync(TpTask task, string mapName, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return task.GetBigMapCenterPoint(mapName);
            }
            catch (Exception exception) when (attempt < MapReadAttempts && exception is not OperationCanceledException)
            {
                await Task.Delay(MapReadInterval, cancellationToken);
            }
        }
    }

    /// <summary>
    /// 与 TaskRunner 运行独立任务时一样：期间停用用户的实时触发器，结束后抬起所有按键。任务锁由调用方持有
    /// </summary>
    private static async Task RunAsync(Func<Task> run, CancellationToken cancellationToken)
    {
        var handoff = TaskHandoff.Instance;
        handoff.EnterOperator();
        // 脚本停着时，触发器仍归脚本管
        var dispatcher = handoff.IsActive ? null : TaskTriggerDispatcher.InstanceNullable();
        dispatcher?.BeginTask();
        await using var release = cancellationToken.Register(InputHub.ReleaseAll).ConfigureAwait(false);
        try
        {
            await PartyRecord.RunAsync(RunnerContext.Instance, run).ConfigureAwait(false);
        }
        finally
        {
            dispatcher?.EndTask();
            if (BgiHost.Runtime is { } runtime)
            {
                InputHub.ReleaseAll();
                runtime.MaskWindowDrawingBoard.ClearAll();
            }
        }
    }
}
