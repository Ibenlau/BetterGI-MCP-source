using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Recording;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 跟着任务导航走：停稳、按 V、看地上的星光、转向、走一段，再停下重来。
/// 游戏按按下 V 那一刻的位置规划路线，边走边按得到的是上一刻的路线，所以每一段都要先停下再按
/// </summary>
internal sealed partial class GuideActions(IActionGame game, CameraActions camera, MovementActions movement)
{
    /// <summary>松开前进键后角色还会滑一下，停稳了再按 V</summary>
    private static readonly TimeSpan StopSettle = TimeSpan.FromMilliseconds(350);

    /// <summary>按下 V 后星光要一会儿才铺开</summary>
    private static readonly TimeSpan TrailAppear = TimeSpan.FromMilliseconds(800);

    /// <summary>第一次没看到时再等这么久看一次，不重按</summary>
    private static readonly TimeSpan TrailRetry = TimeSpan.FromMilliseconds(500);

    /// <summary>星光偏离正前方超过这个角度才转镜头</summary>
    private const double TurnThreshold = 4;

    /// <summary>转完再看一次，还偏这么多就再修一次。镜头绕着角色转，近处的星光转得比镜头少，第一次常转不够</summary>
    private const double CorrectThreshold = 8;

    /// <summary>任务栏的距离到这么近就算到了</summary>
    private const int ArriveMeters = 5;

    /// <summary>一轮里最多往前走这么久，见 <see cref="GetWalkSeconds"/></summary>
    private static readonly TimeSpan LongestWalk = TimeSpan.FromSeconds(2.5);

    /// <summary>连着这么多次没看到星光就交回</summary>
    private const int MaxMisses = 2;

    /// <summary>连着这么多次走了也没动就交回</summary>
    private const int MaxStuck = 2;

    internal async Task FollowAsync(GameAction action, ActionGuard guard, GameActionOutcome outcome)
    {
        var duration = action.SecondsOr(30);
        var navigate = game.RequireKey(GIActions.QuestNavigation);
        var details = outcome.Details;
        var stopwatch = Stopwatch.StartNew();
        var linesBefore = game.ReadQuestLines();
        var questBefore = ReadQuestTitle(linesBefore);
        int rounds = 0, misses = 0, stuck = 0, seen = 0;
        var distance = ReadDistance(linesBefore);
        // 已经到了就不用走：例如上一次走到时刚好没认出距离
        string result = game.ReadState().InteractPrompt is not null ? "prompt" : distance is { Meters: <= ArriveMeters } ? "arrived" : "time_up";
        // 一轮里除了往前走还要多久：停稳、按键、转向、认字。每台电脑不一样，按走过的最慢一轮算
        var overhead = TimeSpan.Zero;
        try
        {
            // 剩下的时间不够再走一轮就不开始，不然会走到一半被打断，停在路中间。第一轮总要走
            while (result == "time_up" && (rounds == 0 || duration - stopwatch.Elapsed >= overhead + LongestWalk))
            {
                rounds++;
                var startedAt = stopwatch.Elapsed;
                var walked = await FollowRoundAsync().ConfigureAwait(false);
                overhead = TimeSpan.FromTicks(Math.Max(overhead.Ticks, (stopwatch.Elapsed - startedAt - walked).Ticks));
            }

            distance = ReadDistance(game.ReadQuestLines());
        }
        catch (OperationCanceledException) when (guard.StopReason is { } reason)
        {
            result = reason;
            throw;
        }
        finally
        {
            // 半路被停下也要说清走到哪了。那时不再截图，距离是最近一轮读到的
            details["result"] = result;
            details["rounds"] = rounds;
            details["trailSeen"] = seen;
            details["distanceM"] = distance?.Meters;
            details["height"] = distance?.Height;
            details["seconds"] = Math.Round(stopwatch.Elapsed.TotalSeconds, 1);
        }

        // 没走到要让模型接手；在 AI 脚本里也要停下，后面的对话、交互多半接不上
        if (outcome.StopReason is null && result is "no_trail" or "stuck" or "time_up")
        {
            outcome.StopReason = ActionStopReasons.GuideLost;
        }

        return;

        // 走一轮，有了结果就写进 result。返回往前走了多久
        async Task<TimeSpan> FollowRoundAsync()
        {
            await guard.DelayAsync(StopSettle).ConfigureAwait(false);
            await guard.PressAsync(navigate, ActionTools.TapDuration).ConfigureAwait(false);
            await guard.DelayAsync(TrailAppear).ConfigureAwait(false);
            var trail = await ReadTrailAsync(guard).ConfigureAwait(false);
            if (!trail.IsFound)
            {
                result = ++misses >= MaxMisses ? "no_trail" : result;
                return TimeSpan.Zero;
            }

            misses = 0;
            seen++;
            if (!await FaceTrailAsync(trail, guard, outcome).ConfigureAwait(false))
            {
                result = outcome.StopReason!;
                return TimeSpan.Zero;
            }

            var walk = new GameAction { Kind = GameActionKinds.Move, Direction = "forward", Seconds = GetWalkSeconds(trail.Reach) };
            var start = game.ReadThumbnail();
            var moved = new GameActionOutcome();
            var walkedFrom = stopwatch.Elapsed;
            await movement.MoveAsync(walk, game.ReadState(), guard, moved).ConfigureAwait(false);
            var walked = stopwatch.Elapsed - walkedFrom;
            if (moved.StopReason == ActionStopReasons.InteractPrompt)
            {
                result = "prompt";
                return walked;
            }

            if (moved.StopReason is { } reason)
            {
                outcome.StopReason = reason;
                result = reason;
                return walked;
            }

            // 顶着墙走时角色在动、星光在闪，画面也会小变，所以要变得够多才算走动了
            stuck = ActionTools.IsClimbing(start, game.ReadThumbnail()) ? 0 : stuck + 1;
            var lines = game.ReadQuestLines();
            distance = ReadDistance(lines) ?? distance;
            if (stuck >= MaxStuck)
            {
                result = "stuck";
            }
            else if (ReadDistance(lines) is { Meters: <= ArriveMeters })
            {
                result = "arrived";
            }
            else if (questBefore is not null && ReadQuestTitle(lines) is { } quest && !QuestText.IsSame(questBefore, quest))
            {
                result = "quest_changed";
            }

            return walked;
        }
    }

    /// <summary>星光刚按出来可能还没铺开，没看到时等一下再看一次</summary>
    private async Task<GuideTrail> ReadTrailAsync(ActionGuard guard)
    {
        var trail = game.ReadGuideTrail();
        if (trail.IsFound)
        {
            return trail;
        }

        await guard.DelayAsync(TrailRetry).ConfigureAwait(false);
        return game.ReadGuideTrail();
    }

    /// <summary>转到星光指的方向。星光还亮着，转完不用再按 V 就能核对</summary>
    /// <returns>能不能接着走</returns>
    private async Task<bool> FaceTrailAsync(GuideTrail trail, ActionGuard guard, GameActionOutcome outcome)
    {
        var turn = GetTurn(trail);
        if (Math.Abs(turn) < TurnThreshold)
        {
            return true;
        }

        var turned = new GameActionOutcome();
        await camera.LookAsync(turn, null, null, guard, turned).ConfigureAwait(false);
        if (turned.StopReason is { } reason)
        {
            outcome.StopReason = reason;
            return false;
        }

        if (game.ReadGuideTrail() is { IsFound: true } after && GetTurn(after) is var rest && Math.Abs(rest) >= CorrectThreshold)
        {
            await camera.LookAsync(rest, null, null, guard, turned).ConfigureAwait(false);
        }

        return true;
    }

    private static double GetTurn(GuideTrail trail) => CameraActions.ToAngles(trail.Aim!.Value.X, trail.Aim.Value.Y).Turn;

    /// <summary>星光铺得越远，前面越是直路，一次走久一点；短了多半要拐弯或快到了，少走一点再看</summary>
    internal static double GetWalkSeconds(int reach) => reach switch
    {
        >= 500 => 2.5,
        >= 250 => 1.5,
        _ => 0.8
    };

    /// <summary>任务名下面那行距离，例如“高处 30m”“低处 43m”“28m”。没有时为 null</summary>
    internal static (int Meters, string? Height)? ReadDistance(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var text = line.Replace(" ", string.Empty);
            var match = DistanceLine().Match(text);
            if (match.Success && int.TryParse(match.Groups["m"].Value, out var meters))
            {
                return (meters, text.Contains("高处") ? "高处" : text.Contains("低处") ? "低处" : null);
            }
        }

        return null;
    }

    private static string? ReadQuestTitle(IReadOnlyList<string> lines) => QuestText.Clean(lines) is { } quest ? QuestText.GetTitle(quest) : null;

    /// <summary>距离行很短，前面可能有“高处”“低处”和箭头</summary>
    [GeneratedRegex(@"^\D{0,6}(?<m>\d{1,5})(m|米)\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex DistanceLine();
}
