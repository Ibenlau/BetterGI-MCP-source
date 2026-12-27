using System;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Observation;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 切换角色、元素视野和瞄准射击
/// </summary>
internal sealed class CombatActions(IActionGame game, CameraActions camera)
{
    private static readonly GIActions[] SwitchMembers =
        [GIActions.SwitchMember1, GIActions.SwitchMember2, GIActions.SwitchMember3, GIActions.SwitchMember4];

    /// <summary>
    /// 进入瞄准后最多看几次画面。一进瞄准就自动开始蓄力，蓄满时的特效会盖住整个画面约半秒，
    /// 正好赶上就找不到目标（2026-12-23 夜兰实机遇到），要等它散开再看
    /// </summary>
    private const int MaxAimLooks = 6;

    internal async Task ElementalSightAsync(TimeSpan duration, ActionGuard guard, GameActionOutcome outcome)
    {
        var key = game.RequireKey(GIActions.ElementalSight);
        // 截图要在按住期间完成，多留出取图的时间
        guard.Hold(key, duration + TimeSpan.FromSeconds(5));
        try
        {
            await guard.DelayAsync(duration).ConfigureAwait(false);
            outcome.Images.Add(new GameActionImage("elemental_sight", await game.ObserveAsync(1, guard.Token).ConfigureAwait(false)));
        }
        finally
        {
            guard.Release(key);
        }
    }

    internal async Task SwitchCharacterAsync(int slot, FrameState before, ActionGuard guard, GameActionOutcome outcome)
    {
        if (before.ActiveCharacter == slot)
        {
            outcome.Details["switched"] = true;
            return;
        }

        var key = game.RequireKey(SwitchMembers[slot - 1]);
        int? active = null;
        // 换人有 1 秒冷却，第一次可能按空
        for (var attempt = 0; attempt < 2 && active != slot; attempt++)
        {
            await guard.PressAsync(key, ActionTools.TapDuration).ConfigureAwait(false);
            for (var i = 0; i < 4 && active != slot; i++)
            {
                await guard.DelayAsync(TimeSpan.FromMilliseconds(200)).ConfigureAwait(false);
                active = game.ReadState().ActiveCharacter;
            }
        }

        outcome.Details["switched"] = active is null ? null : active == slot;
    }

    /// <summary>
    /// 先把目标转到正中，再进入瞄准。附射出前后两张图，模型可以按准星位置修正下一箭
    /// </summary>
    internal async Task AimShotAsync(GameAction action, ActionGuard guard, GameActionOutcome outcome)
    {
        var aimKey = game.RequireKey(GIActions.SwitchAimingMode);
        var attackKey = game.RequireKey(GIActions.NormalAttack);
        using var tracker = action is { X: { } targetX, Y: { } targetY } ? camera.CreateTracker(targetX, targetY) : null;
        if (action is { X: { } x, Y: { } y })
        {
            await camera.LookAtAsync(x, y, tracker!, guard, outcome).ConfigureAwait(false);
        }

        guard.Hold(aimKey, ActionTools.TapDuration);
        try
        {
            await guard.DelayAsync(ActionTools.TapDuration).ConfigureAwait(false);
            guard.Release(aimKey);
            await ShootAsync(tracker, attackKey, action.SecondsOr(1.8), guard, outcome).ConfigureAwait(false);
        }
        finally
        {
            // 截图失败之类的也要把弓放下。急停、失焦之后不能再按键，只能如实说
            if (guard.StopReason is null)
            {
                await guard.PressAsync(aimKey, ActionTools.TapDuration).ConfigureAwait(false);
            }
            else
            {
                outcome.Details["aiming"] = true;
                outcome.Warn("停下时角色还举着弓在瞄准，走路和转镜头都会不一样。换一次角色就会退出瞄准。");
            }
        }
    }

    /// <summary>已经在瞄准了：对准、蓄力、射出</summary>
    private async Task ShootAsync(TargetTracker? tracker, User32.VK attackKey, TimeSpan charge, ActionGuard guard, GameActionOutcome outcome)
    {
        await guard.DelayAsync(TimeSpan.FromMilliseconds(600)).ConfigureAwait(false);
        if (tracker is not null)
        {
            // 进入瞄准时镜头会换位置，还会自己偏几度，要再校正一次
            bool? centered = null;
            var isSeen = false;
            tracker.Scale = (1, 1);
            for (var i = 0; i < MaxAimLooks; i++)
            {
                if (i > 0)
                {
                    await guard.DelayAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
                }

                using var frame = game.ReadGrayFrame();
                if (tracker.LocateZoomed(frame) is not { } error)
                {
                    continue;
                }

                isSeen = true;
                if (Math.Max(Math.Abs(error.Turn), Math.Abs(error.Pitch)) <= CameraActions.CenterTolerance)
                {
                    centered = true;
                    break;
                }

                // 挪的时候特效可能盖上来，只能推算挪了多少，所以挪完要再看一次才算数
                centered = await camera.CenterAsync(tracker, error, camera.AimGain, guard).ConfigureAwait(false) == false ? false : null;
            }

            outcome.Details["centered"] = centered;
            if (centered != true)
            {
                outcome.Warn("进入瞄准后没能确认准星对准了目标，这一箭可能射偏。看射出前的画面，按准星和目标的偏差修正坐标再射。");
            }

            if (!isSeen && outcome.Details["yawAfter"] is double targetYaw && await camera.ReadYawAsync(guard).ConfigureAwait(false) is { } yaw)
            {
                // 画面上找不到目标时，至少把方位转回来
                await camera.TurnToAsync(yaw, targetYaw, camera.AimGain, guard).ConfigureAwait(false);
            }
        }

        guard.Hold(attackKey, charge + TimeSpan.FromSeconds(5));
        try
        {
            await guard.DelayAsync(charge).ConfigureAwait(false);
            outcome.Images.Add(new GameActionImage("before_release", await game.ObserveAsync(2, guard.Token).ConfigureAwait(false)));
        }
        finally
        {
            guard.Release(attackKey);
        }

        await guard.DelayAsync(TimeSpan.FromMilliseconds(700)).ConfigureAwait(false);
        outcome.Images.Add(new GameActionImage("after_shot", await game.ObserveAsync(2, guard.Token).ConfigureAwait(false)));
    }
}
