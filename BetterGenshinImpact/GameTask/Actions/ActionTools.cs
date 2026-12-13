using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Observation;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 各类动作共用的小工具
/// </summary>
internal static class ActionTools
{
    /// <summary>点按一个键的时长。30 帧时也能保证跨过一帧以上</summary>
    internal static readonly TimeSpan TapDuration = TimeSpan.FromMilliseconds(70);

    /// <summary>动作结束到截图之间的等待，让画面稳定下来</summary>
    internal static readonly TimeSpan SettleDuration = TimeSpan.FromMilliseconds(300);

    /// <summary>是否明确认出在操控角色。认不出时为 false</summary>
    internal static bool IsPlaying(this string scene) => scene is FrameScenes.World or FrameScenes.Domain;

    /// <summary>动作指定的秒数</summary>
    internal static TimeSpan SecondsOr(this GameAction action, double defaultValue) => TimeSpan.FromSeconds(action.Seconds ?? defaultValue);

    /// <summary>动作对应的按键。用户没有绑定时说明原因</summary>
    internal static User32.VK RequireKey(this IActionGame game, GIActions action)
    {
        return game.GetKey(action)
               ?? throw new GameActionRejectedException("key_not_bound", $"BetterGI 的键位设置里没有给“{action}”指定按键，动作没有执行。");
    }

    /// <summary>把光标移到界面上的一点，并等游戏反应过来</summary>
    internal static async Task PointAtAsync(this IActionGame game, double x, double y, ActionGuard guard)
    {
        var isOnGame = false;
        guard.Send(() => isOnGame = game.MoveCursor(x, y));
        if (!isOnGame)
        {
            throw ClickSafety.Covered();
        }

        await guard.DelayAsync(TimeSpan.FromMilliseconds(80)).ConfigureAwait(false);
    }

    /// <summary>每隔一小会儿看一次画面，直到符合条件</summary>
    /// <returns>是否等到</returns>
    internal static async Task<bool> WaitUntilAsync(this IActionGame _, Func<bool> condition, TimeSpan timeout, ActionGuard guard)
    {
        var stopwatch = Stopwatch.StartNew();
        do
        {
            await guard.DelayAsync(TimeSpan.FromMilliseconds(100)).ConfigureAwait(false);
            if (condition())
            {
                return true;
            }
        } while (stopwatch.Elapsed < timeout);

        return false;
    }

    /// <summary>两张缩略图是否明显不同</summary>
    internal static bool IsDifferent(byte[] first, byte[] second)
    {
        return first.Length != second.Length
               || first.Zip(second, (a, b) => Math.Abs(a - b)).Count(x => x > 12) > first.Length / 100;
    }
}
