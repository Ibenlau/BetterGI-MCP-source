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
            throw ClickSafety.Covered(game);
        }

        await guard.DelayAsync(TimeSpan.FromMilliseconds(80)).ConfigureAwait(false);
    }

    /// <summary>
    /// 边做边看画面时用：这一帧没截到就返回 null，由调用方跳过、下一帧再看。
    /// 让异常传出去的话，看画面的那个任务会悄悄退出，后面再也没人看
    /// </summary>
    internal static FrameState? TryReadState(this IActionGame game)
    {
        try
        {
            return game.ReadState();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>同上：没截到就当没有，下一轮再看</summary>
    internal static bool TryHasExitDoor(this IActionGame game)
    {
        try
        {
            return game.HasExitDoor();
        }
        catch (Exception)
        {
            return false;
        }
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

    /// <summary>
    /// 只用 Esc 一级一级返回，直到能操控角色，不点任何按钮。已经能操控时不能再按：大世界里会打开菜单，秘境里会弹出退出框
    /// </summary>
    /// <returns>是否回到了能操控的画面</returns>
    internal static async Task<bool> ReturnToPlayingAsync(this IActionGame game, ActionGuard guard)
    {
        for (var i = 0; i < 5 && !game.ReadState().Scene.IsPlaying(); i++)
        {
            await guard.PressAsync(User32.VK.VK_ESCAPE, TapDuration).ConfigureAwait(false);
            await game.WaitUntilAsync(() => game.ReadState().Scene.IsPlaying(), TimeSpan.FromMilliseconds(1200), guard).ConfigureAwait(false);
        }

        return game.ReadState().Scene.IsPlaying();
    }

    /// <summary>两张缩略图是否明显不同</summary>
    internal static bool IsDifferent(byte[] first, byte[] second)
    {
        return first.Length != second.Length || CountChanged(first, second) > first.Length / 100;
    }

    /// <summary>
    /// 整个画面是不是都变了，用来看镜头转没转。实机量过：转 17 度以上有 48% 以上的格子变化，
    /// 站着不动时风吹草动、文字淡出不到 15%
    /// </summary>
    internal static bool IsViewChanged(byte[] first, byte[] second)
    {
        return first.Length != second.Length || CountChanged(first, second) > first.Length * 3 / 10;
    }

    /// <summary>爬墙时有没有往上走。实机量过：被挡住时不到 4% 的格子变化，在爬时 20% 以上</summary>
    internal static bool IsClimbing(byte[] first, byte[] second)
    {
        return first.Length != second.Length || CountChanged(first, second) > first.Length / 10;
    }

    private static int CountChanged(byte[] first, byte[] second)
    {
        return first.Zip(second, (a, b) => Math.Abs(a - b)).Count(x => x > 12);
    }

    /// <summary>看小变化用的灰度图大小。1080p 下约 10 像素合成一格，细线、小图标还看得出</summary>
    internal const int DetailWidth = 192;

    internal const int DetailHeight = 108;

    /// <summary>灰度超出点击前的范围这么多才算新的</summary>
    private const int DetailThreshold = 12;

    /// <summary>新变化至少有这么多格才算数，约一个小图标</summary>
    private const int MinNewPixels = 8;

    /// <summary>点击前旁边这么多格内出现过的灰度，点完再出现不算新变化，动画稍微挪了位置也不算</summary>
    private const int MotionMargin = 1;

    /// <summary>
    /// 点完画面有没有新变化：点完两次看到的灰度，都超出点击前这一格附近出现过的范围，才算新的。
    /// <paramref name="first"/> 和 <paramref name="before"/> 是点击前相隔半秒取的两张，
    /// <paramref name="middle"/> 和 <paramref name="after"/> 是点完相隔半秒取的两张。
    /// 看整张图：给棋子下命令时，新出现的路线画在棋子和目标之间，点击处可能一点没变。
    /// 只算两次都在的：慢慢起伏的烟雾、一闪而过的波纹不会两次都超出。
    /// 2026-12-16 俯视地图实机 22 次点击：下了命令的 13 次 9–35 格，没反应的 9 次 0–6 格
    /// </summary>
    internal static bool HasNewChange(byte[] first, byte[] before, byte[] middle, byte[] after)
    {
        if (first.Length != before.Length || middle.Length != before.Length || after.Length != before.Length)
        {
            return true;
        }

        int height = before.Length / DetailWidth, count = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < DetailWidth; x++)
            {
                var (low, high) = RangeAround(first, before, x, y, height);
                int now = middle[y * DetailWidth + x], later = after[y * DetailWidth + x];
                if ((now < low || now > high) && (later < low || later > high) && ++count >= MinNewPixels)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>点击前两张图里，这一格附近出现过的灰度范围，两头各放宽一点</summary>
    private static (int Low, int High) RangeAround(byte[] first, byte[] before, int x, int y, int height)
    {
        int low = 255, high = 0;
        for (var ny = Math.Max(0, y - MotionMargin); ny <= Math.Min(height - 1, y + MotionMargin); ny++)
        {
            for (var nx = Math.Max(0, x - MotionMargin); nx <= Math.Min(DetailWidth - 1, x + MotionMargin); nx++)
            {
                var i = ny * DetailWidth + nx;
                low = Math.Min(low, Math.Min(first[i], before[i]));
                high = Math.Max(high, Math.Max(first[i], before[i]));
            }
        }

        return (low - DetailThreshold, high + DetailThreshold);
    }
}
