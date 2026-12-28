using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Observation;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 转动镜头。水平方向看小地图，指向目标时看画面，都会按实际效果校正
/// </summary>
internal sealed class CameraActions(IActionGame game)
{
    /// <summary>
    /// 垂直方向转 1 度所需的鼠标移动量，大约是水平方向的多少倍。
    /// 游戏灵敏度为默认值时实测在 3–4.5 之间，只作初始估计，有目标时再看画面校正
    /// </summary>
    private const double PitchFactor = 4;

    /// <summary>目标离画面正中在这个角度以内就算对准，1 度约为画面高度的 2%</summary>
    internal const double CenterTolerance = 0.6;

    /// <summary>预计目标至少动这么多度，才用来量镜头转动和目标移动的比例</summary>
    private const double MinScaleStep = 1.5;

    /// <summary>转向到位的误差。小地图朝向的分辨率约 0.5 度</summary>
    private const double YawTolerance = 1;

    /// <summary>转这么多度以上，才能从画面看出镜头转没转</summary>
    private const double VisibleTurn = 15;

    /// <summary>转完还差这么多度以上算没到位，连着几次就重新学镜头比例</summary>
    private const double MissTolerance = 5;

    /// <summary>刚传送完时游戏可能还没接受镜头输入，最多重发几次</summary>
    private const int MaxTurnRetries = 4;

    /// <summary>平时的镜头灵敏度</summary>
    private readonly CameraGain _gain = new(() => game.InitialCountsPerDegree);

    private CameraGain? _aimGain;

    /// <summary>瞄准时的灵敏度在游戏里是单独的设置，所以分开学习。默认和平时一样，没学到时就用平时的</summary>
    internal CameraGain AimGain => _aimGain ??= new CameraGain(() => game.InitialCountsPerDegree, () => _gain.CountsPerDegree);

    /// <summary>
    /// 水平方向按小地图闭环转到位；俯仰没有可靠的读数，只能按水平方向学到的比例估计
    /// </summary>
    internal async Task LookAsync(double? turnDeg, double? yawDeg, double? pitchDeg, ActionGuard guard, GameActionOutcome outcome)
    {
        var details = outcome.Details;
        if (turnDeg is not null || yawDeg is not null)
        {
            var start = await ReadYawAsync(guard).ConfigureAwait(false);
            details["yawBefore"] = start;
            if (start is null && yawDeg is not null)
            {
                // 不知道现在朝哪，就算不出该转多少
                outcome.Fail("读不出当前朝向，没有转到指定方位。请改用 turnDeg 按相对角度转。");
                return;
            }

            if (start is null)
            {
                await MoveCameraAsync(turnDeg!.Value * _gain.CountsPerDegree, 0, guard).ConfigureAwait(false);
                details["yawAfter"] = null;
                details["turnedDeg"] = null;
            }
            else
            {
                var target = yawDeg ?? start.Value + turnDeg!.Value;
                var resets = _gain.Resets;
                var end = await TurnToAsync(start.Value, target, _gain, guard).ConfigureAwait(false);
                details["yawAfter"] = end;
                details["turnedDeg"] = end is null ? null : Math.Round(Normalize(end.Value - start.Value), 1);
                details["yawErrorDeg"] = end is null ? null : Math.Round(Math.Abs(Normalize(target - end.Value)), 1);
                if (_gain.Resets > resets)
                {
                    details["cameraReset"] = true;
                    outcome.Warn("镜头连着几次没转到位，已清掉学到的灵敏度，下一次会重新校准。请看新画面再转一次；还转不动，多半是过场、技能动画锁住了镜头。");
                }
                else if (end is not null && Math.Abs(Normalize(target - end.Value)) > VisibleTurn)
                {
                    outcome.Warn("镜头没有转到位，请看新画面，需要时再转一次。");
                }
            }
        }

        if (pitchDeg is { } pitch)
        {
            await MoveCameraAsync(0, -pitch * _gain.CountsPerDegree * PitchFactor, guard).ConfigureAwait(false);
            details["pitchEstimated"] = true;
        }
    }

    /// <summary>每转 60 度截一格，拼成一张图，每格标着方位。转完回到原来的方向</summary>
    internal async Task LookAroundAsync(ActionGuard guard, GameActionOutcome outcome)
    {
        const int count = 6;
        var tiles = new List<Mat>();
        var yaws = new List<double?>();
        try
        {
            for (var i = 0; i < count; i++)
            {
                // 画面的横向视野约 70 度，相邻两格会有少许重叠
                yaws.Add(await ReadYawAsync(guard).ConfigureAwait(false) is { } yaw ? Math.Round(yaw) : null);
                tiles.Add(game.ReadAroundTile());
                await LookAsync(360.0 / count, null, null, guard, outcome).ConfigureAwait(false);
                await guard.DelayAsync(ActionTools.SettleDuration).ConfigureAwait(false);
            }

            // 这里的转动数据只是最后一步的，留着会让人误解
            outcome.Details.Clear();
            outcome.Details["yaws"] = yaws;
            var captions = yaws.Select((x, i) => FormattableString.Invariant($"#{i + 1}  yawDeg {(x is null ? "?" : x)}")).ToList();
            outcome.Images.Add(new GameActionImage("around", await game.ObserveAroundAsync(tiles, captions, guard.Token).ConfigureAwait(false)));
        }
        finally
        {
            tiles.ForEach(x => x.Dispose());
        }
    }

    internal async Task LookAtAsync(int x, int y, ActionGuard guard, GameActionOutcome outcome)
    {
        using var tracker = CreateTracker(x, y);
        await LookAtAsync(x, y, tracker, guard, outcome).ConfigureAwait(false);
    }

    /// <summary>把目标转到正中，并说明转了多少、是否对准</summary>
    internal async Task LookAtAsync(int x, int y, TargetTracker tracker, ActionGuard guard, GameActionOutcome outcome)
    {
        var details = outcome.Details;
        var before = await ReadYawAsync(guard).ConfigureAwait(false);
        var centered = await CenterAsync(tracker, ToAngles(x, y), _gain, guard).ConfigureAwait(false);
        var after = await ReadYawAsync(guard).ConfigureAwait(false);
        details["yawBefore"] = before;
        details["yawAfter"] = after;
        details["turnedDeg"] = before is null || after is null ? null : Math.Round(Normalize(after.Value - before.Value), 1);
        details["centered"] = centered;
    }

    internal TargetTracker CreateTracker(int x, int y)
    {
        var (turn, pitch) = ToAngles(x, y);
        using var frame = game.ReadGrayFrame();
        return new TargetTracker(frame, turn, pitch);
    }

    /// <summary>
    /// 分几步把目标转到正中，每步都看目标实际移动了多少。镜头绕着角色转，近处的目标在画面上动得比镜头少，
    /// 而且到了正中常被角色挡住，所以要趁还看得见时量出比例
    /// </summary>
    /// <param name="tracker">记住了转动前画面的跟踪器</param>
    /// <param name="target">目标现在相对正中的角度</param>
    /// <param name="gain">当前镜头状态的灵敏度</param>
    /// <param name="guard">看护</param>
    /// <returns>按画面跟踪到正中为 true，没能对准为 false，始终没在画面上找到目标为 null</returns>
    internal async Task<bool?> CenterAsync(TargetTracker tracker, (double Turn, double Pitch) target, CameraGain gain, ActionGuard guard)
    {
        var (scaleX, scaleY) = tracker.Scale;
        var isTracked = false;
        bool isScaleXKnown = false, isScaleYKnown = false;
        // 瞄准时镜头没动，朝向读数也会漂 2–3 度（2026-12-23 实机），只看画面
        var yaw = gain == AimGain ? null : await ReadYawAsync(guard).ConfigureAwait(false);
        for (var i = 0; i < 8; i++)
        {
            var distance = Math.Max(Math.Abs(target.Turn), Math.Abs(target.Pitch));
            if (distance <= CenterTolerance)
            {
                return isTracked ? true : null;
            }

            // 比例还没量准时先转一部分，太快转到正中就看不见目标了
            var part = distance <= 3 ? 1 : i == 0 ? 0.45 : distance > 8 ? 0.6 : 1;
            var turn = Math.Clamp(target.Turn * part * scaleX, -60, 60);
            var pitch = target.Pitch * part * scaleY;
            await MoveCameraAsync(turn * gain.CountsPerDegree, -pitch * gain.CountsPerDegree * PitchFactor, guard).ConfigureAwait(false);
            await guard.DelayAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);

            var (newYaw, isSettled) = yaw is null ? default : await ReadSettledYawAsync(guard).ConfigureAwait(false);
            if (yaw is not null && newYaw is not null)
            {
                // 水平方向有小地图可读，以实际转过的角度为准
                var actual = Normalize(newYaw.Value - yaw.Value);
                if (IsYawStuck(turn, actual) || IsYawJump(turn, actual))
                {
                    newYaw = null;
                }
                else
                {
                    var before = gain.CountsPerDegree;
                    Learn(gain, turn, actual, isSettled, guard);
                    turn = actual;
                    // 垂直方向按同一个灵敏度换算。它变了，这一步的角度和已量出的比例都要跟着变，否则同一个误差补两次
                    pitch *= before / gain.CountsPerDegree;
                    scaleY *= isScaleYKnown ? before / gain.CountsPerDegree : 1;
                }
            }

            yaw = newYaw;
            (double Turn, double Pitch) expected = (target.Turn - turn / scaleX, target.Pitch - pitch / scaleY);
            using var frame = game.ReadGrayFrame();
            var isExpected = isScaleXKnown || isScaleYKnown
                ? ((double Turn, double Pitch) x) => (!isScaleXKnown || IsConsistent(turn / scaleX, target.Turn - x.Turn))
                                                     && (!isScaleYKnown || IsConsistent(pitch / scaleY, target.Pitch - x.Pitch))
                : (Func<(double Turn, double Pitch), bool>?)null;
            if (tracker.Locate(frame, expected.Turn, expected.Pitch, isExpected) is { } found
                && IsPlausible(turn, target.Turn - found.Turn, 1.5) && IsPlausible(pitch, target.Pitch - found.Pitch, 3))
            {
                isTracked = true;
                isScaleXKnown |= Math.Abs(turn / scaleX) >= MinScaleStep;
                isScaleYKnown |= Math.Abs(pitch / scaleY) >= MinScaleStep;
                scaleX = Adjust(scaleX, turn / scaleX, target.Turn - found.Turn);
                scaleY = Adjust(scaleY, pitch / scaleY, target.Pitch - found.Pitch);
                tracker.Scale = (scaleX, scaleY);
                target = found;
            }
            else
            {
                target = expected;
            }
        }

        return isTracked ? false : null;

        // 目标移动的方向和幅度要与镜头的转动相称，否则是认成了别的东西，比如会飘动的宠物。俯仰没有读数，放宽一些
        static bool IsPlausible(double commanded, double moved, double tolerance)
        {
            var (min, max) = commanded >= 0 ? (0.0, commanded * 1.6) : (commanded * 1.6, 0.0);
            return moved >= min - tolerance && moved <= max + tolerance;
        }

        // 前一步已量出目标动多少，这一步差太多就是认成了旁边远近不同的东西
        static bool IsConsistent(double expected, double moved)
        {
            return Math.Abs(moved - expected) <= Math.Max(1.2, Math.Abs(expected) * 0.4);
        }

        // 转得太少时误差占比大，不用来修正
        static double Adjust(double scale, double expected, double actual)
        {
            return Math.Abs(expected) < MinScaleStep ? scale : Math.Clamp(scale / Math.Clamp(actual / expected, 0.4, 2.5), 0.25, 4);
        }
    }

    /// <summary>画面上的一点相对正中的角度，向右、向上为正</summary>
    internal static (double Turn, double Pitch) ToAngles(int x, int y)
    {
        return TargetTracker.ToAngles((x - 500) * 1.92, (500 - y) * 1.08, TargetTracker.FocalLength);
    }

    /// <summary>
    /// 没有小地图的画面（如活动里的炮台视角）可能读出一个固定不变的假朝向。
    /// 转了不少，读数却几乎没变，就不再信它，否则会以为没转而一直加量转过头
    /// </summary>
    private static bool IsYawStuck(double commanded, double actual)
    {
        return Math.Abs(commanded) >= 3 && Math.Abs(actual) < Math.Abs(commanded) * 0.15;
    }

    /// <summary>
    /// 朝向偶尔会认反，或突然跳到别的方向：转的方向反了，或多出好几倍。信了它，会以为目标已经到了画面外面，越转越远。
    /// 前后两次读数各漂 2–3 度是正常的，差得不多时不算
    /// </summary>
    private static bool IsYawJump(double commanded, double actual)
    {
        return Math.Abs(actual - commanded) > 6 && (actual * commanded < 0 || Math.Abs(actual) > Math.Abs(commanded) * 3);
    }

    /// <summary>转到目标方位，返回最后读到的朝向。连着几次没转到位时，会清掉 <paramref name="gain"/> 学到的值</summary>
    internal async Task<double?> TurnToAsync(double yaw, double target, CameraGain gain, ActionGuard guard)
    {
        var end = await TurnAsync(yaw, target, gain, guard).ConfigureAwait(false);
        // 读不出朝向时不算没到位：炮台这类画面没有小地图，学到的值还要留着推算
        if (end is not null)
        {
            gain.Report(Math.Abs(Normalize(target - end.Value)) <= MissTolerance);
        }

        return end;
    }

    private async Task<double?> TurnAsync(double yaw, double target, CameraGain gain, ActionGuard guard)
    {
        var current = yaw;
        var isSettled = false;
        // 读数跟着镜头变过，就是真的朝向。之后的小幅微调读数可能晚一点才变，不能当成假朝向
        var isYawReal = false;
        var retries = 0;
        for (var i = 0; i < 16; i++)
        {
            var error = Normalize(target - current);
            if (Math.Abs(error) <= YawTolerance)
            {
                if (isSettled)
                {
                    break;
                }

                // 镜头有惯性，再读一次确认真的停下了
                isSettled = true;
                await guard.DelayAsync(TimeSpan.FromMilliseconds(120)).ConfigureAwait(false);
            }
            else
            {
                isSettled = false;
                // 单次不超过 60 度：比例还没学准时也不会转过半圈，避免分不清方向
                var step = Math.Clamp(error, -60, 60);
                var view = game.ReadThumbnail();
                await MoveCameraAsync(step * gain.CountsPerDegree, 0, guard).ConfigureAwait(false);
                await guard.DelayAsync(TimeSpan.FromMilliseconds(130)).ConfigureAwait(false);
                var next = await ReadYawAsync(guard).ConfigureAwait(false);
                var isRead = true;
                if (next is not null && Math.Abs(Normalize(next.Value - current) - step) > Math.Max(3, Math.Abs(step) * 0.15))
                {
                    // 和预计差得多：可能是朝向还没跟上，也可能有人在动鼠标。读稳了再信
                    (next, isRead) = await ReadSettledYawAsync(guard).ConfigureAwait(false);
                }

                if (next is null)
                {
                    return null;
                }

                if (!isYawReal && IsYawStuck(step, Normalize(next.Value - current)))
                {
                    if (Math.Abs(step) < VisibleTurn || ActionTools.IsViewChanged(view, game.ReadThumbnail()))
                    {
                        return null;
                    }

                    // 画面也没变，是镜头真的没转，等一下再发
                    if (retries++ == MaxTurnRetries)
                    {
                        return current;
                    }

                    await guard.DelayAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false);
                    current = await ReadYawAsync(guard).ConfigureAwait(false) ?? current;
                    continue;
                }

                isYawReal = true;
                Learn(gain, step, Normalize(next.Value - current), isRead, guard);
                current = next.Value;
                continue;
            }

            if (await ReadYawAsync(guard).ConfigureAwait(false) is not { } confirmed)
            {
                return null;
            }

            current = confirmed;
        }

        return current;
    }

    /// <summary>
    /// 只在这一步确实是自己转的时候学：读数已经稳定，动作没被停下（失焦、急停），也没有弹出光标（界面、对话会锁住镜头）
    /// </summary>
    private void Learn(CameraGain gain, double expected, double actual, bool isSettled, ActionGuard guard)
    {
        guard.Token.ThrowIfCancellationRequested();
        if (isSettled && !game.IsCursorVisible())
        {
            gain.Learn(expected, actual);
        }
    }

    internal async Task<double?> ReadYawAsync(ActionGuard guard)
    {
        for (var i = 0; i < 3; i++)
        {
            if (game.ReadYaw() is { } yaw)
            {
                return yaw;
            }

            await guard.DelayAsync(TimeSpan.FromMilliseconds(60)).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>小地图朝向有时晚一拍才跟上镜头，读到不再变为止，否则会以为没转够而把灵敏度学偏</summary>
    /// <returns>最后读到的朝向，以及它有没有停下。一直在变时，多半是有人在动鼠标</returns>
    private async Task<(double? Yaw, bool IsSettled)> ReadSettledYawAsync(ActionGuard guard)
    {
        var yaw = await ReadYawAsync(guard).ConfigureAwait(false);
        for (var i = 0; i < 5 && yaw is not null; i++)
        {
            await guard.DelayAsync(TimeSpan.FromMilliseconds(100)).ConfigureAwait(false);
            var next = await ReadYawAsync(guard).ConfigureAwait(false);
            if (next is null || Math.Abs(Normalize(next.Value - yaw.Value)) <= YawTolerance)
            {
                return (next, next is not null);
            }

            yaw = next;
        }

        return (yaw, false);
    }

    /// <summary>分成小步匀速移动，一次移动太多时游戏可能丢掉一部分</summary>
    private async Task MoveCameraAsync(double dx, double dy, ActionGuard guard)
    {
        var steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy)) / 40));
        int sentX = 0, sentY = 0;
        for (var i = 1; i <= steps; i++)
        {
            var x = (int)Math.Round(dx * i / steps);
            var y = (int)Math.Round(dy * i / steps);
            var (stepX, stepY) = (x - sentX, y - sentY);
            guard.Send(() => game.MoveCamera(stepX, stepY));
            (sentX, sentY) = (x, y);
            if (i < steps)
            {
                await guard.DelayAsync(TimeSpan.FromMilliseconds(10)).ConfigureAwait(false);
            }
        }
    }

    /// <summary>换算到 (-180, 180]</summary>
    internal static double Normalize(double degrees)
    {
        var value = degrees % 360;
        return value > 180 ? value - 360 : value <= -180 ? value + 360 : value;
    }
}
