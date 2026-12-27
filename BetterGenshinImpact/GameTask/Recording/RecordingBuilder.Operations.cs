using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// AI 跑图时离开大世界的那几段：点界面、传送；以及事后看是白做了的：走错又传送走的路、没爬上去的墙
/// </summary>
internal sealed partial class RecordingBuilder
{
    /// <summary>在一个界面里点超过这么多次，多半是小游戏或解谜，不照着点</summary>
    private const int MaxMenuClicks = 8;

    /// <summary>接着点在旁边这么近的地方，是上一下点偏了。单位和点击坐标一样，0–1000</summary>
    private const int CorrectedX = 20;

    private const int CorrectedY = 30;

    /// <summary>传送动作落地后不到一秒就记下，离得更久的是另一次</summary>
    private const double LandedSeconds = 5;

    /// <summary>最后一下操作后，这么久以内回到大世界，才算是它关掉了界面</summary>
    private const double CloseSeconds = 4;

    /// <summary>两次爬墙的墙根离这么近、朝向差这么少，中间又退到过墙根后面这么远，才算同一面墙重爬了一次</summary>
    private const double SameWallRange = 3;

    private const double SameWallDegrees = 45;

    private const double FellRange = 2;

    /// <summary>自动拾取一看到提示就按，提示只闪一下。路上有这样的提示，走的这一段就不是白走</summary>
    private const double PickSeconds = 1;

    /// <summary>上一次传送或做成一件事之后，从第几步、第几个样本开始，以及那时已经记下的需要的能力和提醒</summary>
    private (int Step, int Sample, int Straights, IReadOnlyList<string> Needs, int Warnings) _segment = (0, 0, 0, [], 0);

    /// <summary>看过前面几步有没有做成什么</summary>
    private int _checkedSteps;

    /// <summary>剪掉了几段走完就传送走的路</summary>
    private int _deadEnds;

    /// <summary>最近一次写进步骤的爬墙，爬到第几个样本</summary>
    private int _climbedTo;

    /// <summary>有几处界面是照着 AI 点过的位置点的</summary>
    private int _repeatedMenus;

    /// <summary>AI 在这段时间里做了什么，接在交接的说明后面。没有 AI 参与时为空</summary>
    private string DescribeActions((bool IsWorld, int Start, int End) run) => DescribeActions(_ai.GetCompleted(_samples[run.Start].T, _samples[run.End - 1].T));

    private static string DescribeActions(IEnumerable<AiAction> actions) => AiActionLog.Summarize(actions) is { Length: > 0 } done ? $"。当时 AI 做了：{done}" : string.Empty;

    /// <summary>AI 在界面里操作过的：固定的几下照着点，说不准的写成交接</summary>
    /// <returns>是不是处理好了，没有时按看到的画面整理</returns>
    private bool PassOperations((bool IsWorld, int Start, int End) run, HashSet<string> scenes, int promptAt, string? prompt, bool isInteracted, bool isReturned)
    {
        // 看地图时点的，要么是传送，看落在哪就知道；要么只是在看
        var operations = _ai.GetCompleted(_samples[run.Start].T, _samples[run.End - 1].T + 0.25)
            .Where(x => GetSceneAt(x.PressedAt) is FrameScenes.Menu or FrameScenes.Unknown).ToList();
        var clicks = operations.Count(x => x.Kind == GameActionKinds.ClickUi);
        var isDialog = scenes.Contains(FrameScenes.Dialog);
        if (operations.Count == 0 || (scenes.Contains(FrameScenes.Map) && !isDialog))
        {
            return false;
        }

        if (!isDialog && isReturned && (prompt is not null || isInteracted) && CanRepeat(run, operations))
        {
            StepInto(promptAt);
            Flush(true);
            AddInteract(prompt, promptAt);
            RepeatOperations(operations);
            return true;
        }

        if (clicks == 0)
        {
            return false;
        }

        StepInto(promptAt);
        Flush(true);
        AddInteract(prompt, promptAt);
        if (isDialog)
        {
            // 推进对话的步骤碰到界面会停下，碰到认不出的会一直等，不如一开始就说清楚
            var choices = GetChoices(_samples[run.Start..run.End]);
            var chosen = choices.Count > 0 ? $"对话里依次选了：{string.Join("、", choices)}。" : string.Empty;
            AddHandoff(Cut($"录制时这段剧情中途要操作界面，AI 点了 {clicks} 次，照着点不一定对。请看画面做完，回到大世界再接着跑。{chosen}", 300));
        }
        else
        {
            var isUnknown = operations.Any(x => x.Kind == GameActionKinds.ClickUi && GetSceneAt(x.PressedAt) == FrameScenes.Unknown);
            var place = isUnknown ? "一个认不出的界面（可能是解谜或小游戏）" : "一个界面";
            AddHandoff($"录制时 AI 在这里打开了{place}，点了 {clicks} 次。每个人、每一次看到的内容可能不同，没有照着点。请看画面处理好，回到大世界再接着跑；没有要做的就直接接着跑");
        }

        return true;
    }

    /// <summary>
    /// 能不能照着做一遍：全程在同一个带关闭按钮的界面里，只点了几下、滚动或返回，最后一下关掉了界面，中间没有别人插手
    /// </summary>
    private bool CanRepeat((bool IsWorld, int Start, int End) run, List<AiAction> operations)
    {
        var (from, to) = (_samples[run.Start].T, _samples[run.End].T);
        return operations.All(x => x.Kind is GameActionKinds.ClickUi or GameActionKinds.Scroll or GameActionKinds.Back
                                   && GetSceneAt(x.PressedAt) == FrameScenes.Menu)
            && operations.Count(x => x.Kind == GameActionKinds.ClickUi) <= MaxMenuClicks
            && operations.Count <= MaxMenuClicks * 2
            && to - operations[^1].PressedAt <= CloseSeconds
            && _ai.GetUnattended(from, to) < FlickerSeconds;
    }

    private void RepeatOperations(List<AiAction> operations)
    {
        _repeatedMenus++;
        _steps.Add(new GameAction { Kind = GameActionKinds.WaitFor, Until = new AiScriptCondition { Scene = FrameScenes.Menu }, Seconds = 10 });
        for (var i = 0; i < operations.Count; i++)
        {
            var action = operations[i].Action;
            if (i + 1 < operations.Count && IsCorrected(action, operations[i + 1].Action))
            {
                continue;
            }

            // 界面打开、翻页都有动画
            _steps.Add(new GameAction { Kind = GameActionKinds.Wait, Seconds = 1 });
            _steps.Add(action with { FrameId = null, Notes = [] });
        }

        _steps.Add(WaitForWorld());

        // 位置一模一样的不算：可能就是要点好几下，例如加数量
        static bool IsCorrected(GameAction first, GameAction next) =>
            first.Kind == GameActionKinds.ClickUi && next.Kind == GameActionKinds.ClickUi && (first.X != next.X || first.Y != next.Y)
            && Math.Abs(first.X!.Value - next.X!.Value) <= CorrectedX && Math.Abs(first.Y!.Value - next.Y!.Value) <= CorrectedY;
    }

    /// <summary>这一段里 AI 用传送动作去了哪。认不出落在哪时照着传。从哪出发决定去哪个同名的点，所以出发的地方也要认得</summary>
    private GameAction? FindTeleportAction((bool IsWorld, int Start, int End) run) =>
        _last is not null && GetTeleports(run).LastOrDefault(x => x.Kind == GameActionKinds.Teleport) is { } teleport
            ? teleport.Action with { FrameId = null, Notes = [] }
            : null;

    /// <summary>这一段里 AI 做的传送：用传送动作，或自己在地图上点</summary>
    private IEnumerable<AiAction> GetTeleports((bool IsWorld, int Start, int End) run)
    {
        var (from, to) = (_samples[run.Start].T, _samples[run.End - 1].T);
        return _ai.Completed.Where(x => (x.Kind == GameActionKinds.Teleport && x.End >= from && x.End - to <= LandedSeconds)
            || (x.Kind == GameActionKinds.ClickUi && x.PressedAt >= from && x.PressedAt <= to && GetSceneAt(x.PressedAt) == FrameScenes.Map));
    }

    /// <summary>
    /// AI 走错了又传送走的，不用再走一遍：从上一次做成事（交互、打怪、剧情、换任务阶段、交接）到传送走之间的路都剪掉。
    /// 路上可能自动拾取过的、走到了刚好换任务阶段的、中间有人插手的、不知道传送到哪的，都留着
    /// </summary>
    private void DropDeadEnd((bool IsWorld, int Start, int End) run, TrackPoint? landing)
    {
        MarkProgress(run.Start);
        if ((!HasTrack && _teleport is null && _steps.Count == _segment.Step)
            || landing is not { } at || findTeleport(at, LandingRange) is null || !GetTeleports(run).Any()
            || _ai.GetUnattended(_samples[_segment.Sample].T, _samples[run.Start].T) >= IdleSeconds
            || (_stageChanges.TryPeek(out var change) && change.T <= _samples[run.End].T + StageSeconds) || HasQuickPrompt(_segment.Sample, run.Start))
        {
            return;
        }

        _deadEnds += _track.Count > 1 && _track.Any(x => x.DistanceTo(_track[0]) > IdleRange) || _steps.Count > _segment.Step ? 1 : 0;
        RemoveSteps(_segment.Step);
        _track.Clear();
        // 打过架的，前面的路和传送还在同一条路线里
        _teleport = _legs.Count > 0 ? _teleport : null;
        _straights.RemoveRange(_segment.Straights, _straights.Count - _segment.Straights);
        _warnings.RemoveRange(_segment.Warnings, _warnings.Count - _segment.Warnings);
        _needs.Clear();
        _needs.UnionWith(_segment.Needs);
    }

    private void StartSegment(int sample) => (_segment, _checkedSteps) = ((_steps.Count, sample, _straights.Count, [.. _needs], _warnings.Count), _steps.Count);

    /// <summary>到这个样本之前写了走路、爬墙以外的步骤，就是做成了事，前面的路不是白走</summary>
    private void MarkProgress(int sample)
    {
        if (_ai.Any && _steps.Skip(_checkedSteps).Any(x => !IsWalk(x)))
        {
            StartSegment(sample);
        }

        _checkedSteps = _steps.Count;
    }

    /// <summary>只是走过去、爬过去，没有打怪</summary>
    private bool IsWalk(GameAction step) => step.Kind == GameActionKinds.Climb
        || (step is { Kind: GameActionKinds.Path, Until: null } && JObject.Parse(_paths[step.File!])["positions"]!.All(x => x["action"] is null));

    /// <summary>去掉从这一步起的步骤和它们的路线</summary>
    private void RemoveSteps(int from)
    {
        foreach (var file in _steps.Skip(from).Select(x => x.File).OfType<string>())
        {
            _paths.Remove(file);
        }

        _steps.RemoveRange(from, _steps.Count - from);
    }

    /// <summary>有没有一闪就没了的交互提示</summary>
    private bool HasQuickPrompt(int from, int to)
    {
        for (int start = from, i = from + 1; i <= to; i++)
        {
            if (i < to && _samples[i].Prompt == _samples[start].Prompt)
            {
                continue;
            }

            if (_samples[start].Prompt is not null && _samples[i - 1].T - _samples[start].T < PickSeconds && i < to && _samples[i].Prompt is not { Length: > 0 })
            {
                return true;
            }

            start = i;
        }

        return false;
    }

    /// <summary>从这里开始爬墙的写成一步。挂在墙上时做的事没法边爬边做，爬之前先做：有的角色要开了技能才爬得上去</summary>
    /// <param name="i">从第几个样本开始</param>
    /// <param name="run">这一段大世界</param>
    /// <param name="isLocated">知不知道自己在哪</param>
    /// <returns>爬到第几个样本，不是在爬时为 null</returns>
    private int? PassClimb(int i, (bool IsWorld, int Start, int End) run, bool isLocated)
    {
        if (GetClimbEnd(i, run.End) is not { } top)
        {
            return null;
        }

        // 贴着墙时认不出位置是常有的，起爬时知道在哪就行
        PassKeyActions(top, isLocated || IsNearLast(i));
        AddClimb(i, top, run);
        return top;
    }

    /// <summary>AI 自己松手下来的，没有爬上去</summary>
    private bool IsGivenUp(int start, int end) =>
        _ai.Completed.Any(x => x.Kind == GameActionKinds.Drop && x.PressedAt >= _samples[start].T && x.PressedAt <= _samples[end].T + FlickerSeconds);

    /// <summary>
    /// 又从同一处墙根往同一个方向爬，说明上一次没爬上去或掉下来了，只留这一次。
    /// 上一次走到墙根的那几步还要用：路线是停在它前面的。
    /// 坐标没有高度，中间没有退到墙后面的可能是台阶一样的两面墙，都留着
    /// </summary>
    /// <param name="start">这一次从第几个样本开始爬</param>
    /// <param name="yaw">这一次朝哪爬</param>
    /// <param name="approach">这一次走到墙根的几步</param>
    /// <returns>换成从上一次的路线接着走到这一次的墙根</returns>
    private List<MapPoint>? DropFailedClimb(int start, double yaw, List<MapPoint>? approach)
    {
        var failed = _steps.FindLastIndex(x => x.Kind == GameActionKinds.Climb);
        if (!_ai.Any || failed < _segment.Step || failed < 0 || _legs.Count > 0 || _teleport is not null
            || _steps[failed].Approach is not { Count: > 0 } before || (approach?[^1] ?? (_track.Count > 0 ? ToMapPoint(_track[^1]) : null)) is not { } wall
            || !_steps.Skip(failed + 1).All(IsWalk) || Math.Abs(CameraActions.Normalize(yaw - _steps[failed].YawDeg!.Value)) > SameWallDegrees
            || wall.Map != before[^1].Map || Math.Sqrt(Math.Pow(wall.X - before[^1].X, 2) + Math.Pow(wall.Y - before[^1].Y, 2)) > SameWallRange
            || !_samples[_climbedTo..start].Select(PointOf).OfType<TrackPoint>().Any(IsBehind))
        {
            return approach;
        }

        RemoveSteps(failed);
        _track.Clear();
        return RouteCleaner.Thin([.. before, wall]);

        // 朝向正北 0、顺时针，坐标往西、往北变大
        bool IsBehind(TrackPoint point)
        {
            var angle = _steps[failed].YawDeg!.Value * Math.PI / 180;
            return (point.X - before[^1].X) * -Math.Sin(angle) + (point.Y - before[^1].Y) * Math.Cos(angle) <= -FellRange;
        }
    }

    /// <summary>AI 跑图时剪掉的、对不上的，都说清楚</summary>
    private void WarnActions()
    {
        if (_deadEnds > 0)
        {
            Warn($"有 {_deadEnds} 段路 AI 走完就传送走了，路上没有交互、打怪和剧情，没有写进脚本。");
        }

        if (_repeatedMenus > 0)
        {
            Warn($"有 {_repeatedMenus} 处界面是照着 AI 点过的位置点的，画面和录制时不同就会点错，第一次回放时要留意。");
        }

        if (_idlePresses.Count > 0)
        {
            Warn($"AI 按了交互键但提示没变，当作没按上，没有写进步骤。如果是并排的几个同名东西，回放时会少拿：{string.Join("、", _idlePresses.Take(10))}。");
        }

        if (_passedPrompts.Count > 0)
        {
            Warn($"这些提示不见时 AI 没有按交互键，可能是自动拾取，也可能是走开了，没有写进步骤：{string.Join("、", _passedPrompts.Take(10))}。");
        }
    }
}
