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
        var charge = action.SecondsOr(1.8);
        using var tracker = action is { X: { } targetX, Y: { } targetY } ? camera.CreateTracker(targetX, targetY) : null;
        if (action is { X: { } x, Y: { } y })
        {
            await camera.LookAtAsync(x, y, tracker!, guard, outcome).ConfigureAwait(false);
        }

        await guard.PressAsync(aimKey, ActionTools.TapDuration).ConfigureAwait(false);
        await guard.DelayAsync(TimeSpan.FromMilliseconds(600)).ConfigureAwait(false);
        if (tracker is not null)
        {
            // 进入瞄准时镜头会换位置，还会自己偏几度，要再校正一次
            bool? centered = null;
            using (var frame = game.ReadGrayFrame())
            {
                if (tracker.LocateZoomed(frame) is { } error)
                {
                    centered = Math.Max(Math.Abs(error.Turn), Math.Abs(error.Pitch)) <= CameraActions.CenterTolerance
                               || await camera.CenterAsync(tracker, error, camera.AimGain, guard).ConfigureAwait(false) == true;
                }
            }

            outcome.Details["centered"] = centered;
            if (centered is null && outcome.Details["yawAfter"] is double targetYaw && await camera.ReadYawAsync(guard).ConfigureAwait(false) is { } yaw)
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
        await guard.PressAsync(aimKey, ActionTools.TapDuration).ConfigureAwait(false);
    }
}
