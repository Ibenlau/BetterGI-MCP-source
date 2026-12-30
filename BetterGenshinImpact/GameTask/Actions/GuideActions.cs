using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Recording;

namespace BetterGenshinImpact.GameTask.Actions;

/// <summary>
/// 跟着任务导航走：停稳、按 V、看地上的星光（平视看不到就从头顶往下看）、转向、走一段，再停下重来。
/// 游戏按按下 V 那一刻的位置规划路线，边走边按得到的是上一刻的路线，所以每一段都要先停下再按
/// </summary>
internal sealed partial class GuideActions(IActionGame game, CameraActions camera, MovementActions movement, PromptSearch search)
{
    /// <summary>星光偏离正前方超过这个角度才转镜头</summary>
    private const double TurnThreshold = 4;

    /// <summary>转完再看一次，还偏这么多就再修一次。镜头绕着角色转，近处的星光转得比镜头少，第一次常转不够</summary>
    private const double CorrectThreshold = 8;

    /// <summary>任务栏的距离到这么近就算到了</summary>
    private const int ArriveMeters = 5;

    /// <summary>一轮里最多往前走这么久，见 <see cref="GetWalkSeconds"/></summary>
    private static readonly TimeSpan LongestWalk = TimeSpan.FromSeconds(2.5);

    /// <summary>走一段最多十来米。离目标一下子远了这么多，就不是走出来的，是掉下去了</summary>
    private const int FallMeters = 15;

    /// <summary>连着这么多次走了也没动就交回</summary>
    private const int MaxStuck = 2;

    /// <summary>连着这么多次朝星光转过去却看不到了，就是认错了，交回</summary>
    private const int MaxLost = 2;

    /// <summary>攀上了墙、滑翔了，或者离目标一下子远了很多：已经不在路线上</summary>
    internal const string LeftRoute = "left_route";

    internal const string LowHealth = "low_health";

    /// <summary>找提示要在这之前结束：到了整个动作的时限会被打断，已经走到了也说不清</summary>
    private static readonly TimeSpan SearchBefore = TimeSpan.FromSeconds(37);

    private readonly GuideSight _sight = new(game, camera);

    internal Task RunAsync(GameAction action, ActionGuard guard, GameActionOutcome outcome) =>
        action.LookOnly ? LookAsync(guard, outcome) : FollowAsync(action, guard, outcome);

    /// <summary>只看不走：从头顶往下看一眼路线，附任务和距离</summary>
    private async Task LookAsync(ActionGuard guard, GameActionOutcome outcome)
    {
        var navigate = game.RequireKey(GIActions.QuestNavigation);
        await _sight.TrackAsync(navigate, game.ReadQuestLines(), guard).ConfigureAwait(false);
        var glance = await _sight.LookDownAsync(navigate, false, guard, outcome).ConfigureAwait(false);
        outcome.Images.Add(new GameActionImage(GuideSight.Label, glance.Image));
        outcome.Details["result"] = "looked";
        ReportQuest(game.ReadQuestLines(), null, outcome.Details);
        GuideSight.Report(glance, outcome.Details);
        if (!glance.Trail.IsFound)
        {
            outcome.Warn("按了 V，没认出地上的星光：可能已经在任务的搜索范围里，没有在追踪的任务，或者地面太亮。先看图里有没有，再看小地图上的任务图标。");
        }
    }

    private async Task FollowAsync(GameAction action, ActionGuard guard, GameActionOutcome outcome)
    {
        var duration = action.SecondsOr(25);
        var navigate = game.RequireKey(GIActions.QuestNavigation);
        var details = outcome.Details;
        var stopwatch = Stopwatch.StartNew();
        var lines = game.ReadQuestLines();
        var distance = ReadDistance(lines);
        var start = game.ReadState();
        string? quest = null;
        GuideGlance? glance = null;
        int rounds = 0, stuck = 0, seen = 0, lost = 0;
        // 已经到了就不用走：例如上一次走到时刚好没认出距离
        string result = start.InteractPrompt is not null ? "prompt" : distance is { Meters: <= ArriveMeters } ? "arrived" : "time_up";
        // 一轮里除了往前走和往下看还要多久：停稳、按键、转向、认字。每台电脑不一样，按走过的最慢一轮算
        var overhead = TimeSpan.Zero;
        try
        {
            if (result == "time_up")
            {
                lines = await _sight.TrackAsync(navigate, lines, guard).ConfigureAwait(false);
                distance = ReadDistance(lines) ?? distance;
                quest = ReadTrackedQuest(lines);
            }

            // 剩下的时间不够再走一轮就不开始，不然会走到一半被打断，停在路中间。第一轮总要走
            while (result == "time_up" && (rounds == 0 || duration - stopwatch.Elapsed >= overhead + LongestWalk))
            {
                rounds++;
                var startedAt = stopwatch.Elapsed;
                var varying = await FollowRoundAsync().ConfigureAwait(false);
                overhead = TimeSpan.FromTicks(Math.Max(overhead.Ticks, (stopwatch.Elapsed - startedAt - varying).Ticks));
            }

            // 走到了却没有提示，多半还差一两步。目标在高处、低处时不找，免得从边上掉下去
            if (result == "arrived" && distance is { Height: null } && SearchBefore - stopwatch.Elapsed is var left && left > TimeSpan.Zero)
            {
                var found = await search.FindAsync(left < PromptSearch.Longest ? left : PromptSearch.Longest, guard).ConfigureAwait(false);
                details["searched"] = true;
                result = found.Found is not null ? "prompt" : found.Stopped is LeftRoute or LowHealth ? found.Stopped : result;
            }

            // 这一次没认出来时，留着路上读到的
            lines = game.ReadQuestLines();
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
            ReportQuest(lines, distance, details);
            details["seconds"] = Math.Round(stopwatch.Elapsed.TotalSeconds, 1);
        }

        if (outcome.StopReason is not null || result is "prompt" or "arrived" or "quest_changed")
        {
            return;
        }

        // 没走到要让模型接手；在 AI 脚本里也要停下，后面的对话、交互多半接不上
        outcome.StopReason = ActionStopReasons.GuideLost;
        // 附一张从头顶往下看的，好决定往哪绕。血少时先脱身要紧；攀着、滑翔时按键会变成别的动作
        if (glance is null && result != LowHealth && game.ReadState().Motion is null)
        {
            glance = await _sight.LookDownAsync(navigate, false, guard, outcome).ConfigureAwait(false);
        }

        if (glance is not null)
        {
            GuideSight.Report(glance, details);
            outcome.Images.Add(new GameActionImage(GuideSight.Label, glance.Image));
        }

        return;

        // 第一轮总要走完，后面的不能超出给的时间
        bool HasTime(TimeSpan needed) => rounds == 1 || duration - stopwatch.Elapsed > needed;

        // 走一轮，有了结果就写进 result。返回往下看和往前走一共花了多久
        async Task<TimeSpan> FollowRoundAsync()
        {
            // 角色已经不在上次看的地方
            glance = null;
            var trail = await _sight.PressAndReadAsync(navigate, false, guard).ConfigureAwait(false);
            var looked = TimeSpan.Zero;
            if (!trail.IsFound)
            {
                var lookedFrom = stopwatch.Elapsed;
                glance = await _sight.LookDownAsync(navigate, true, guard, outcome).ConfigureAwait(false);
                // 俯视只看得到脚边几米，转过去平视也看到了才走
                trail = glance.Trail.IsFound ? await _sight.PressAndReadAsync(navigate, false, guard).ConfigureAwait(false) : default;
                looked = stopwatch.Elapsed - lookedFrom;
                if (!trail.IsFound)
                {
                    result = "no_trail";
                    return looked;
                }
            }

            seen++;
            trail = await FaceTrailAsync(trail, guard).ConfigureAwait(false);
            if (!trail.IsFound)
            {
                // 可能认错了，走过去会掉下高处。不走，再按一次 V 重新看
                result = ++lost >= MaxLost ? "no_trail" : result;
                return looked;
            }

            lost = 0;
            var seconds = GetWalkSeconds(trail.Reach);
            if (!HasTime(TimeSpan.FromSeconds(seconds)))
            {
                return looked;
            }

            var walk = new GameAction { Kind = GameActionKinds.Move, Direction = "forward", Seconds = seconds };
            var view = game.ReadThumbnail();
            var moved = new GameActionOutcome();
            var walkedFrom = stopwatch.Elapsed;
            await movement.MoveAsync(walk, game.ReadState(), guard, moved, x => PromptSearch.GetDanger(x, start)).ConfigureAwait(false);
            var varying = looked + stopwatch.Elapsed - walkedFrom;
            glance = null;
            if (moved.StopReason is { } reason)
            {
                result = reason == ActionStopReasons.InteractPrompt ? "prompt" : reason;
                outcome.StopReason = reason is ActionStopReasons.InteractPrompt or LeftRoute or LowHealth ? null : reason;
                return varying;
            }

            // 顶着墙走时角色在动、星光在闪，画面也会小变，所以要变得够多才算走动了
            stuck = ActionTools.IsClimbing(view, game.ReadThumbnail()) ? 0 : stuck + 1;
            lines = game.ReadQuestLines();
            var (last, now) = (distance, ReadDistance(lines));
            distance = now ?? distance;
            if (stuck >= MaxStuck)
            {
                result = "stuck";
            }
            else if (now is { Meters: <= ArriveMeters })
            {
                result = "arrived";
            }
            // 原来那句还在就没变：旁边多出来的可能是走近的人的名牌
            else if (quest is not null && QuestText.Clean(lines) is { } text && !text.Split('\n').Any(x => QuestText.IsSame(quest, x)))
            {
                result = "quest_changed";
            }
            else if (now is not null && last is not null && now.Value.Meters - last.Value.Meters > FallMeters)
            {
                result = LeftRoute;
            }

            return varying;
        }
    }

    /// <summary>转到星光指的方向。星光还亮着，转完不用再按 V 就能核对</summary>
    /// <returns>
    /// 转过之后看到的星光，走多久按它算：路线在侧面时横着铺得很长，转过去才看得出前面多远就要拐弯。
    /// 转完看不到时为默认值
    /// </returns>
    private async Task<GuideTrail> FaceTrailAsync(GuideTrail trail, ActionGuard guard)
    {
        var turn = GetTurn(trail);
        if (Math.Abs(turn) < TurnThreshold)
        {
            return trail;
        }

        await camera.LookAsync(turn, null, null, guard, new GameActionOutcome()).ConfigureAwait(false);
        var after = await _sight.ReadTrailAsync(null, false, guard).ConfigureAwait(false);
        if (after.IsFound && GetTurn(after) is var rest && Math.Abs(rest) >= CorrectThreshold)
        {
            await camera.LookAsync(rest, null, null, guard, new GameActionOutcome()).ConfigureAwait(false);
        }

        return after;
    }

    private static double GetTurn(GuideTrail trail) => CameraActions.ToAngles(trail.Aim!.Value.X, trail.Aim.Value.Y).Turn;

    /// <summary>前面直着的一段越长，一次走得越久；短了是要拐弯或快到了，少走一点再看</summary>
    internal static double GetWalkSeconds(int reach) => reach switch
    {
        >= 500 => 2.5,
        >= 250 => 1.5,
        _ => 0.8
    };

    /// <summary>现在的任务、离目标多远、在高处还是低处，免得模型再截一次小图去认</summary>
    /// <param name="lines">任务栏的文字</param>
    /// <param name="last">这次没认出距离时，用路上最近读到的</param>
    /// <param name="details">结果</param>
    internal static void ReportQuest(IReadOnlyList<string> lines, (int Meters, string? Height)? last, Dictionary<string, object?> details)
    {
        var distance = ReadDistance(lines) ?? last;
        details["quest"] = ReadTrackedQuest(lines);
        details["distanceM"] = distance?.Meters;
        details["height"] = distance?.Height;
    }

    /// <summary>
    /// 在追踪的任务现在要做什么：距离上面那一句。走到别的任务附近时，那个任务会排在下面，它没有距离，不能拿来配这个距离。
    /// 没读到距离时取最后一句，没有可用的文字时为 null
    /// </summary>
    internal static string? ReadTrackedQuest(IReadOnlyList<string> lines)
    {
        var text = QuestText.Clean(lines.TakeWhile(x => ReadDistance([x]) is null)) ?? QuestText.Clean(lines);
        return text is null ? null : QuestText.GetTitle(text);
    }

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

    /// <summary>距离行很短，前面可能有“高处”“低处”和箭头</summary>
    [GeneratedRegex(@"^\D{0,6}(?<m>\d{1,5})(m|米)\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex DistanceLine();
}
