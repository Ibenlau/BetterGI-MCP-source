using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Observation;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 按小地图坐标走准一小段：看一次位置，转过去走一小步，再看。
/// 地图追踪离目标 2 以内就算到，爬墙差 0.3 就可能被横梁挡住，窄缝也过不去
/// </summary>
internal sealed class WalkActions(IActionGame game, CameraActions camera)
{
    /// <summary>离拐点这么近就算到</summary>
    private const double PointRange = 0.5;

    /// <summary>在屋檐、崖边离拐点这么近才算到，差 0.5 就可能踩空</summary>
    private const double EdgeRange = 0.25;

    /// <summary>在墙根左右最多偏这么多</summary>
    private const double SideRange = 0.15;

    /// <summary>走一步却只动了这么点，算没走动</summary>
    private const double MinMove = 0.1;

    /// <summary>每个拐点最多走几步</summary>
    private const int MaxSteps = 15;

    /// <summary>连着几步没走动，就是被挡住了</summary>
    private const int MaxStuck = 3;

    private const double MinPress = 0.06;

    private const double MaxPress = 0.6;

    /// <summary>松手后还会滑一小段，等停稳再看位置</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(300);

    /// <summary>按住一秒大约走多远。初始值取自实机录制的跑步速度，之后按实际走出的距离修正</summary>
    private double _speed = 4.9;

    /// <summary>沿着拐点走到墙根，再正对着墙左右挪准。走不准只提醒，照样往下做</summary>
    /// <param name="points">依次经过的拐点，最后一个是墙根</param>
    /// <param name="wallYaw">正对着墙的方位</param>
    /// <param name="guard">看护</param>
    /// <param name="outcome">动作结果</param>
    internal async Task ApproachAsync(IReadOnlyList<MapPoint> points, double wallYaw, ActionGuard guard, GameActionOutcome outcome)
    {
        if (!await FollowAsync(points, true, guard).ConfigureAwait(false) || !await AlignAsync(points[^1], wallYaw, guard, outcome).ConfigureAwait(false))
        {
            outcome.Warn("没有走准到墙根，可能路上被挡住了，或者认不出位置。仍然试着往上爬。");
        }
    }

    /// <summary>依次走准每个拐点</summary>
    /// <param name="points">依次经过的拐点</param>
    /// <param name="canDrop">路上贴到墙时能不能松手下来。在高处不能，会摔下去，也要走得更准</param>
    /// <param name="guard">看护</param>
    /// <returns>是否都走到了</returns>
    internal async Task<bool> FollowAsync(IReadOnlyList<MapPoint> points, bool canDrop, ActionGuard guard)
    {
        foreach (var point in points)
        {
            if (!await WalkToAsync(point, canDrop, guard).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    private async Task<bool> WalkToAsync(MapPoint target, bool canDrop, ActionGuard guard)
    {
        var forward = game.RequireKey(GIActions.MoveForward);
        var at = await ReadPositionAsync(target.Map, guard).ConfigureAwait(false);
        for (var (step, stuck) = (0, 0); at is not null; step++)
        {
            if (GetDistance(at, target) <= (canDrop ? PointRange : EdgeRange))
            {
                return true;
            }

            var state = game.ReadState();
            if (step == MaxSteps || stuck == MaxStuck || !state.Scene.IsPlaying())
            {
                return false;
            }

            if (state.Motion == FrameMotions.Climb)
            {
                if (!canDrop)
                {
                    return false;
                }

                // 蹭到墙上了，先下来
                await guard.PressAsync(game.RequireKey(GIActions.Drop), ActionTools.TapDuration).ConfigureAwait(false);
                await guard.DelayAsync(Settle).ConfigureAwait(false);
            }

            if (!await TurnAsync(GetBearing(at, target), guard).ConfigureAwait(false))
            {
                return false;
            }

            var next = await StepAsync(forward, GetDistance(at, target), at, guard).ConfigureAwait(false);
            stuck = next is not null && GetDistance(at, next) < MinMove ? stuck + 1 : 0;
            at = next;
        }

        return false;
    }

    /// <summary>只管左右：前后差一点没关系，按住前进自然会贴上墙</summary>
    private async Task<bool> AlignAsync(MapPoint foot, double wallYaw, ActionGuard guard, GameActionOutcome outcome)
    {
        if (!await TurnAsync(wallYaw, guard).ConfigureAwait(false))
        {
            return false;
        }

        var at = await ReadPositionAsync(foot.Map, guard).ConfigureAwait(false);
        for (var step = 0; at is not null; step++)
        {
            var offset = MovementActions.GetRightOffset(at, foot, wallYaw);
            outcome.Details["footOffset"] = Math.Round(offset, 2);
            if (Math.Abs(offset) <= SideRange)
            {
                return true;
            }

            if (step == MaxSteps || !game.ReadState().Scene.IsPlaying())
            {
                return false;
            }

            var key = game.RequireKey(offset > 0 ? GIActions.MoveRight : GIActions.MoveLeft);
            at = await StepAsync(key, Math.Abs(offset), at, guard).ConfigureAwait(false);
        }

        return false;
    }

    /// <summary>朝一个方向走一小步</summary>
    /// <returns>停稳后的位置，认不出时为 null</returns>
    private async Task<MapPoint?> StepAsync(User32.VK key, double distance, MapPoint from, ActionGuard guard)
    {
        var seconds = Math.Clamp(distance / _speed, MinPress, MaxPress);
        await guard.PressAsync(key, TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
        await guard.DelayAsync(Settle).ConfigureAwait(false);
        var to = await ReadPositionAsync(from.Map, guard).ConfigureAwait(false);
        if (to is not null)
        {
            // 点按时可能只转了身没走动，速度估低一点，下一步就会按久一点
            _speed = Math.Clamp((_speed + GetDistance(from, to) / seconds) / 2, 1.5, 10);
        }

        return to;
    }

    private async Task<bool> TurnAsync(double yaw, ActionGuard guard)
    {
        var turn = new GameActionOutcome();
        await camera.LookAsync(null, yaw, null, guard, turn).ConfigureAwait(false);
        return turn.StopReason is null;
    }

    private async Task<MapPoint?> ReadPositionAsync(string map, ActionGuard guard)
    {
        for (var i = 0; i < 3; i++)
        {
            if (game.ReadPosition(map) is { } at)
            {
                return at;
            }

            await guard.DelayAsync(TimeSpan.FromMilliseconds(150)).ConfigureAwait(false);
        }

        return null;
    }

    private static double GetDistance(MapPoint from, MapPoint to) => Math.Sqrt((to.X - from.X) * (to.X - from.X) + (to.Y - from.Y) * (to.Y - from.Y));

    /// <summary>从一点看另一点的方位，正北为 0，顺时针。游戏坐标 X 向西、Y 向北</summary>
    private static double GetBearing(MapPoint from, MapPoint to) => (Math.Atan2(from.X - to.X, to.Y - from.Y) * 180 / Math.PI + 360) % 360;
}
