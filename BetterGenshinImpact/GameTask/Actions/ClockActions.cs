using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Observation;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 用派蒙菜单里的时钟调整游戏时间
/// </summary>
internal sealed class ClockActions(IActionGame game)
{
    /// <summary>时钟页的图，在点确认之前截</summary>
    internal const string ClockLabel = "clock";

    /// <summary>
    /// 在派蒙菜单的时钟页调整时间，位置和拨动方法与 SetTimeTask 相同。
    /// 不直接调用它，是因为它的按键不经过看护，失焦和急停时停不下来，失败了也不会告诉调用方
    /// </summary>
    internal async Task SetTimeAsync(int hour, int minute, FrameState before, ActionGuard guard, GameActionOutcome outcome)
    {
        // 只有看到时间走动又停下才算数
        outcome.Details["timeSet"] = false;
        // 还停在别的界面时，再按 Esc 打开的就不是派蒙菜单
        if (!before.Scene.IsPlaying() && !await ReturnToWorldAsync(guard).ConfigureAwait(false))
        {
            outcome.Fail("没能回到游戏主界面，时间没有改。请看画面后用 back 返回，再调一次。");
            return;
        }

        await guard.PressAsync(User32.VK.VK_ESCAPE, ActionTools.TapDuration).ConfigureAwait(false);
        await game.WaitUntilAsync(() => game.ReadState().Scene == FrameScenes.Menu, TimeSpan.FromSeconds(3), guard).ConfigureAwait(false);
        if (game.ReadState().Scene.IsPlaying())
        {
            outcome.Fail("派蒙菜单没有打开，时间没有改。");
            return;
        }

        try
        {
            // 等菜单的展开动画
            await guard.DelayAsync(TimeSpan.FromMilliseconds(600)).ConfigureAwait(false);
            if (!game.HasReturnButton())
            {
                // 没认出是派蒙菜单也接着点，但不能误点到消耗资源的按钮
                await ClickSafety.EnsureAllowedAsync(game, 26, 648, guard).ConfigureAwait(false);
            }

            await ClickAsync(50, 700).ConfigureAwait(false);
            if (await WaitForClockAsync().ConfigureAwait(false) is not { } clock)
            {
                outcome.Fail("没有打开时钟页，时间没有改。当前剧情或区域可能不允许调时间。");
            }
            else
            {
                await TurnDialAsync(ReadClock(clock).Current).ConfigureAwait(false);
                if (ReadDial() is { } target && !IsRequested(target))
                {
                    // 没拨准，或认错了数字。再拨一次，还对不上也照常确认，最后以改完的时间为准
                    await TurnDialAsync(null).ConfigureAwait(false);
                    if (ReadDial() is { } again && !IsRequested(again))
                    {
                        outcome.Warn($"点确认前，表盘看起来停在 {Format(again)}，不是要调的时间。");
                    }
                }

                var isTooClose = game.ReadTexts().Any(t => ScreenWords.Find(t.Text, ClockWords.TooClose) is not null);
                outcome.Images.Add(new GameActionImage(ClockLabel, await game.ObserveAsync(2, guard.Token).ConfigureAwait(false)));
                await ClickAsync(1500, 1000).ConfigureAwait(false);
                await ConfirmTimeAsync(isTooClose).ConfigureAwait(false);
            }
        }
        catch (GameActionRejectedException exception)
        {
            outcome.Fail(exception.Message);
        }

        if (!await ReturnToWorldAsync(guard).ConfigureAwait(false))
        {
            outcome.Fail("没能回到游戏主界面，请看画面后用 back 返回。");
        }

        return;

        // 以下坐标都按 1920×1080
        Task PointAsync(double x, double y) => game.PointAtAsync(x / 1920 * FrameArea.Max, y / 1080 * FrameArea.Max, guard);

        async Task ClickAsync(double x, double y)
        {
            await PointAsync(x, y).ConfigureAwait(false);
            await guard.PressAsync(User32.VK.VK_LBUTTON, ActionTools.TapDuration).ConfigureAwait(false);
            await guard.DelayAsync(TimeSpan.FromMilliseconds(50)).ConfigureAwait(false);
        }

        // 认出时钟页才去拨，菜单布局变了也不会点到别的东西。两个时间都在该在的位置就算，不依赖游戏语言
        async Task<IReadOnlyList<ScreenText>?> WaitForClockAsync()
        {
            for (var i = 0; i < 8; i++)
            {
                await guard.DelayAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false);
                var texts = game.ReadTexts();
                if (ReadClock(texts) is { Current: not null, Target: not null }
                    || texts.Any(t => ScreenWords.Find(t.Text, ClockWords.Titles) is not null))
                {
                    return texts;
                }
            }

            return null;
        }

        // 指针只能往后拨，先在里圈点几下拨到附近，再从外圈拖到准确的位置
        async Task TurnDialAsync(int? current)
        {
            var end = (hour + 6) * 60 + minute - 20;
            foreach (var offset in GetDialClicks(current, hour * 60 + minute))
            {
                var (x, y) = GetDialPoint(30, end + offset);
                await ClickAsync(x, y).ConfigureAwait(false);
            }

            var (startX, startY) = GetDialPoint(150, end + 5);
            var (endX, endY) = GetDialPoint(300, end + 20.5);
            await PointAsync(startX, startY).ConfigureAwait(false);
            guard.Hold(User32.VK.VK_LBUTTON, TimeSpan.FromSeconds(1));
            try
            {
                await guard.DelayAsync(TimeSpan.FromMilliseconds(50)).ConfigureAwait(false);
                await PointAsync(endX, endY).ConfigureAwait(false);
            }
            finally
            {
                guard.Release(User32.VK.VK_LBUTTON);
            }

            await guard.DelayAsync(TimeSpan.FromMilliseconds(200)).ConfigureAwait(false);
        }

        // 记下点确认之前读到的内容，返回表盘停在几点
        int? ReadDial()
        {
            var texts = game.ReadTexts();
            outcome.Details["day"] = texts.Any(t => ScreenWords.IsButton(t.Text, ClockWords.NextDay)) ? "次日"
                : texts.Any(t => ScreenWords.IsButton(t.Text, ClockWords.Today)) ? "今日"
                : null;
            var (current, target) = ReadClock(texts);
            outcome.Details["from"] = Format(current);
            outcome.Details["to"] = Format(target);
            return target;
        }

        // 时间走动时关闭按钮会消失，走完再出现。走完后再读一次当前时间
        async Task ConfirmTimeAsync(bool isTooClose)
        {
            var isPassed = await game.WaitUntilAsync(() => !game.HasCloseButton(), TimeSpan.FromSeconds(3), guard).ConfigureAwait(false)
                           && await game.WaitUntilAsync(game.HasCloseButton, TimeSpan.FromSeconds(25), guard).ConfigureAwait(false);
            var current = ReadClock(game.ReadTexts()).Current;
            outcome.Details["now"] = Format(current);
            if (current is { } value && !IsRequested(value))
            {
                outcome.Fail(isTooClose
                    ? "现在离要调的时间不到 30 分钟，游戏不允许调整。可以等一会儿，游戏里 1 分钟是现实 1 秒。"
                    : "点了确认，但游戏时间没有到要调的时间。");
                return;
            }

            // 没看到时间走动，或读不出时间，就说不准
            outcome.Details["timeSet"] = isPassed && current is not null ? true : null;
        }

        bool IsRequested(int minutes)
        {
            var difference = Math.Abs(minutes - (hour * 60 + minute));
            return Math.Min(difference, 1440 - difference) <= 5;
        }

        static string? Format(int? minutes) => minutes is { } value ? $"{value / 60:00}:{value % 60:00}" : null;
    }

    /// <summary>读时钟页中间的两个时间：“当前时间”和“调整到”</summary>
    /// <returns>从 0 点起的分钟数，读不出的为 null</returns>
    internal static (int? Current, int? Target) ReadClock(IReadOnlyList<ScreenText> texts)
    {
        return (Find(370, 430), Find(500, 560));

        int? Find(int top, int bottom)
        {
            foreach (var text in texts.Where(t => (t.Left + t.Right) / 2 is > 450 and < 550 && (t.Top + t.Bottom) / 2 is var y && y > top && y < bottom))
            {
                // 冒号可能认成全角或漏掉
                var match = Regex.Match(text.Text, @"^\s*(\d{2})\D{0,3}(\d{2})\s*$");
                if (match.Success && int.Parse(match.Groups[1].Value) is var h and < 24 && int.Parse(match.Groups[2].Value) is var m and < 60)
                {
                    return h * 60 + m;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// 拖动之前要在里圈点哪几下。一次最多拨 8 小时，超过半圈游戏可能当成往回拨。
    /// SetTimeTask 总是点三下，离目标不到 16 小时时会多走一整天，所以知道当前时间时只点需要的次数
    /// </summary>
    /// <param name="current">当前时间，从 0 点起的分钟数，读不出时为 null</param>
    /// <param name="target">要调到的时间</param>
    /// <returns>相对拖动起点前一点的分钟数，按先后顺序</returns>
    internal static IReadOnlyList<int> GetDialClicks(int? current, int target)
    {
        var distance = current is { } value ? (target - value + 1440) % 1440 : 1440;
        if (distance < 35)
        {
            // 太近时游戏不让调，只能绕到第二天
            distance = 1440;
        }

        // 里圈离圆心近，一个像素就差几分钟，离目标不到 1 小时时只靠外圈拖
        var count = distance < 60 ? 0 : (int)Math.Ceiling((distance - 20) / 480.0);
        return Enumerable.Range(0, count).Select(i => (i + 1 - count) * 480).ToList();
    }

    /// <summary>时钟表盘上的一点，1920×1080 坐标</summary>
    /// <param name="radius">离圆心的距离</param>
    /// <param name="minutes">从表盘右侧起顺时针的分钟数，一圈 1440</param>
    internal static (double X, double Y) GetDialPoint(double radius, double minutes)
    {
        var angle = minutes * Math.PI / 720;
        return (1441 + radius * Math.Cos(angle), 501.6 + radius * Math.Sin(angle));
    }

    /// <summary>一级一级返回，直到回到大世界。已经在大世界时不能再按，否则又会打开菜单</summary>
    private async Task<bool> ReturnToWorldAsync(ActionGuard guard)
    {
        for (var i = 0; i < 5 && game.ReadState().Scene != FrameScenes.World; i++)
        {
            await guard.PressAsync(User32.VK.VK_ESCAPE, ActionTools.TapDuration).ConfigureAwait(false);
            await game.WaitUntilAsync(() => game.ReadState().Scene == FrameScenes.World, TimeSpan.FromMilliseconds(1200), guard).ConfigureAwait(false);
        }

        return game.ReadState().Scene == FrameScenes.World;
    }
}
