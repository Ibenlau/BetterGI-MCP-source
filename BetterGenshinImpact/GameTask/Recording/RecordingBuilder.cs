using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 一个传送点
/// </summary>
/// <param name="X">游戏坐标</param>
/// <param name="Y">游戏坐标</param>
/// <param name="Name">名称</param>
/// <param name="Map">在哪张地图上</param>
internal sealed record RecordedTeleport(double X, double Y, string Name, string? Map = null);

/// <summary>
/// 整理出来的一个脚本包。录得太长时会有好几个，按顺序接着跑
/// </summary>
internal sealed record RecordedScript(
    IReadOnlyList<GameAction> Steps,
    Dictionary<string, string> Paths,
    RecordingInfo Info,
    string Description);

/// <summary>
/// 把一次录制整理成脚本包的步骤和路线。只看记录，不碰游戏，所以旧记录可以反复整理。
/// 认不准的地方写成交接，不猜
/// </summary>
/// <param name="header">开头信息</param>
/// <param name="samples">看到的状态，按时间排好</param>
/// <param name="events">发生的事，按时间排好</param>
/// <param name="findTeleport">找某个位置附近的传送点，参数依次为位置和最远距离</param>
internal sealed partial class RecordingBuilder(
    RecordHeader header,
    IReadOnlyList<RecordSample> samples,
    IReadOnlyList<RecordEvent> events,
    Func<TrackPoint, double, RecordedTeleport?> findTeleport)
{
    /// <summary>一个脚本包最多几步、几条路线。比控制口的上限小一点，留出以后手改的余地</summary>
    private const int MaxSteps = 90;

    private const int MaxPaths = 45;

    /// <summary>界面一闪而过的时间，多半是认错</summary>
    private const double FlickerSeconds = 1;

    /// <summary>传送后离传送点多近才算用了它，以及开始录时离多近才从它开始</summary>
    internal const double LandingRange = 40;

    private const double StartRange = 15;

    /// <summary>位置变化超过它，就不是走过去的</summary>
    private const double JumpDistance = 50;

    /// <summary>远处就看到血条、跑过去几下打完的：离打完的地方这么近，又待了这么久，才算打过</summary>
    private const double ArenaRange = 10;

    private const double ArenaSeconds = 2;

    private const double IdleSeconds = 25;

    private const double IdleRange = 3;

    private const double LostSeconds = 8;

    /// <summary>回放停下的位置会差 1 左右，所以要走进交互范围这么深，不能停在刚出现提示的边上</summary>
    private const double PromptDepth = 2;

    /// <summary>爬墙前离墙根这么近的一段不交给地图追踪，按坐标走准</summary>
    private const double ClimbApproach = 10;

    /// <summary>
    /// 爬到顶之后离顶这么近的一段也按坐标走准。在屋檐上不能交给地图追踪：
    /// 它抄近路顶在旁边的檐上，约 8 秒没动就当成卡死，往后跳着脱困，会从边上跳下去（2026-12-23 实机遇到）
    /// </summary>
    private const double ClimbLeave = 10;

    /// <summary>走准的那一段，简化后最多偏这么远。平时的 1.2 会把窄缝里的拐弯抹平</summary>
    private const double ApproachTolerance = 0.25;

    /// <summary>走准的那一段，这么小的一步也留着。站着不动时坐标只差 0.01，不会当成抖动</summary>
    private const double ApproachStep = 0.3;

    /// <summary>两次样本隔得比它久，说明中间切出了游戏</summary>
    private const double PauseSeconds = 3;

    /// <summary>任务文字至少持续这么多秒才算，“新任务”的弹窗几秒就消失</summary>
    private const double StageSeconds = 10;

    /// <summary>传送落地的位置和传送点的数据几乎一样，离这么近就可信</summary>
    private const double ExactLanding = 2;

    private readonly RecordSample[] _samples = RemoveOutliers(samples, findTeleport);
    private readonly List<GameAction> _steps = [];
    private readonly Dictionary<string, string> _paths = [];
    private readonly List<TrackPoint> _track = [];

    /// <summary>同一条路线里已经走完的几段，每段走完打一架</summary>
    private readonly List<List<TrackPoint>> _legs = [];
    private readonly List<string> _stages = [];
    private readonly SortedSet<string> _needs = [];
    private readonly List<string> _warnings = [];

    /// <summary>交互提示消失了，但没有坐标，看不出是按了交互键还是走开了</summary>
    private readonly SortedSet<string> _unsureInteractions = new(StringComparer.Ordinal);

    /// <summary>中间认不出位置、只能直接连过去的地方</summary>
    private readonly List<string> _straights = [];
    private Queue<(double T, string Quest)> _stageChanges = [];
    private Queue<RecordEvent> _marks = [];

    /// <summary>下一条路线从这个传送点开始</summary>
    private RecordedTeleport? _teleport;

    /// <summary>最后一次定位到的位置和时刻</summary>
    private (TrackPoint Point, double T)? _last;

    private string _stage = string.Empty;

    /// <summary>最后一次已经写成交互的样本。开宝箱后接着进剧情时，不能再写一次</summary>
    private int _interactedAt = -1;

    internal IReadOnlyList<RecordedScript> Build()
    {
        _stageChanges = new Queue<(double, string)>(FindStages());
        if (_stageChanges.TryDequeue(out var first))
        {
            EnterStage(first.Quest);
        }

        _marks = new Queue<RecordEvent>(events.Where(x => x.Kind == RecordEvent.Mark));
        var runs = FindRuns();
        _fights = new Queue<(int, int)>(AddActionFights(FindFights(runs)));
        MatchActions([.. _fights]);
        for (var i = 0; i < runs.Count; i++)
        {
            if (runs[i].IsWorld)
            {
                FollowWorld(runs[i], i == runs.Count - 1);
            }
            else
            {
                PassGap(runs[i], i + 1 < runs.Count ? runs[i + 1].End : null);
            }
        }

        // 从头到尾站着没动，就没有可回放的路线
        if (_steps.Count > 0 || _teleport is not null || _legs.Count > 0 || _track.Any(x => x.DistanceTo(_track[0]) >= 2))
        {
            Flush(true);
        }

        while (_marks.TryDequeue(out var mark))
        {
            AddMark(mark);
        }

        return Split();
    }

    private static TrackPoint? PointOf(RecordSample sample) => sample is { X: { } x, Y: { } y } ? new TrackPoint(x, y, sample.Motion == FrameMotions.Glide ? sample.Motion : null, sample.Map) : null;

    private static bool IsWorld(RecordSample sample) => sample.Scene == FrameScenes.World;

    /// <summary>这段时间里走不了这么远</summary>
    private static bool IsJump(TrackPoint from, TrackPoint to, double seconds) => to.DistanceTo(from) > JumpDistance / 2 + 12 * seconds;

    /// <summary>和前后都接不上的一两个位置是定位认错，除非刚好在传送点上</summary>
    private static RecordSample[] RemoveOutliers(IReadOnlyList<RecordSample> samples, Func<TrackPoint, double, RecordedTeleport?> findTeleport)
    {
        var result = samples.ToArray();
        var known = Enumerable.Range(0, result.Length).Where(x => PointOf(result[x]) is not null).ToList();
        for (int start = 0, i = 1; i <= known.Count; i++)
        {
            if (i < known.Count && !IsJump(PointOf(result[known[i - 1]])!.Value, PointOf(result[known[i]])!.Value, result[known[i]].T - result[known[i - 1]].T))
            {
                continue;
            }

            var first = PointOf(result[known[start]])!.Value;
            if (i - start < 3 && i - start < known.Count && findTeleport(first, ExactLanding) is null)
            {
                foreach (var at in known[start..i])
                {
                    result[at] = result[at] with { X = null, Y = null };
                }
            }

            start = i;
        }

        return result;
    }

    /// <summary>任务文字什么时候变了。持续一段时间都差不多的才算</summary>
    private IEnumerable<(double, string)> FindStages()
    {
        string? current = null;
        (double T, string Quest)? pending = null;
        foreach (var sample in _samples.Where(x => x.Quest is not null))
        {
            if (current is not null && QuestText.IsSame(current, sample.Quest!))
            {
                pending = null;
            }
            else if (pending is { } candidate && QuestText.IsSame(candidate.Quest, sample.Quest!))
            {
                if (sample.T - candidate.T >= StageSeconds)
                {
                    yield return (candidate.T, current = sample.Quest!);
                    pending = null;
                }
            }
            else
            {
                pending = (sample.T, sample.Quest!);
            }
        }
    }

    /// <summary>把时间线分成在大世界的和不在大世界的，去掉一闪而过的</summary>
    private List<(bool IsWorld, int Start, int End)> FindRuns()
    {
        var isWorld = _samples.Select(IsWorld).ToArray();
        // 先补上大世界里一闪而过的“认不出”和马上就关掉的复苏提示，再去掉剧情中间一闪而过的大世界
        Absorb(false, run => run.All(x => x.Scene is FrameScenes.Unknown or FrameScenes.Defeated));
        Absorb(true, _ => true);
        return Group(isWorld);

        void Absorb(bool value, Func<IEnumerable<RecordSample>, bool> canAbsorb)
        {
            var runs = Group(isWorld);
            for (var i = 1; i < runs.Count - 1; i++)
            {
                var (kind, start, end) = runs[i];
                if (kind == value && _samples[end].T - _samples[start - 1].T < FlickerSeconds && canAbsorb(_samples[start..end]))
                {
                    Array.Fill(isWorld, !value, start, end - start);
                }
            }
        }
    }

    /// <summary>End 不含在内</summary>
    private static List<(bool IsWorld, int Start, int End)> Group(bool[] values)
    {
        var runs = new List<(bool, int, int)>();
        for (int start = 0, i = 1; i <= values.Length; i++)
        {
            if (i == values.Length || values[i] != values[start])
            {
                runs.Add((values[start], start, i));
                start = i;
            }
        }

        return runs;
    }

    private void FollowWorld((bool IsWorld, int Start, int End) run, bool isLastRun)
    {
        (TrackPoint Point, double T)? idle = null;
        double? lostSince = null;
        var isFirstRun = _steps.Count == 0 && !HasTrack && _teleport is null;
        for (var i = run.Start; i < run.End; i++)
        {
            var sample = _samples[i];
            PassEvents(sample.T);
            MarkProgress(i);
            if (i > run.Start && sample.T - _samples[i - 1].T is > PauseSeconds and var paused)
            {
                idle = idle is { } before ? (before.Point, before.T + paused) : null;
                lostSince += paused;
            }

            if (PassFight(i, run, lostSince) is { } fought)
            {
                i = fought;
                (idle, lostSince) = (null, null);
                continue;
            }

            if (PointOf(sample) is not { } point)
            {
                lostSince ??= sample.T;
                if (PassClimb(i, run, false) is { } end)
                {
                    // 贴着墙时认不出位置，这一步也不能少，否则路线会直直穿过墙
                    i = end;
                    idle = null;
                    continue;
                }

                if (_presses.TryGetValue(i, out var press))
                {
                    PassPress(press, i);
                }
                else if (IsPromptGone(i, run))
                {
                    (_ai.IsAttended(sample.T) ? _passedPrompts : _unsureInteractions).Add(sample.Prompt!);
                }

                PassKeyActions(i, false);
                continue;
            }

            CheckContinuity(point, sample.T, lostSince);
            lostSince = null;
            _last = (point, sample.T);

            // 停留要在把这一点算进去之前结算，交接才会插在原地
            if (idle is not { } since || point.DistanceTo(since.Point) > IdleRange)
            {
                EndIdle(idle, sample.T, isFirstRun && _steps.Count == 0);
                idle = (point, sample.T);
            }

            AddPoint(point);
            PassKeyActions(i, true);
            if (PassClimb(i, run, true) is { } top)
            {
                i = top;
                idle = null;
                _last = PointOf(_samples[top]) is { } above ? (above, _samples[top].T) : _last;
                continue;
            }

            if (IsInteraction(i, run))
            {
                AddInteract(i);
                idle = null;
            }
        }

        if (lostSince is { } lost && IsLost(lost, _samples[run.End - 1].T))
        {
            AddLost();
        }
        else if (!isLastRun)
        {
            EndIdle(idle, _samples[run.End - 1].T, isFirstRun && _steps.Count == 0);
        }
    }

    private void CheckContinuity(TrackPoint point, double time, double? lostSince)
    {
        if (lostSince is { } lost && IsLost(lost, time, point))
        {
            AddLost();
        }
        else if (HasTrack && _last is { } last && IsJump(last.Point, point, time - last.T) && (_teleport is null || last.Point.Map != point.Map))
        {
            BreakTrack();
        }
        else if (lostSince is { } since && time - since > FlickerSeconds
            && (_last?.Point ?? (_teleport is { } start ? new TrackPoint(start.X, start.Y, null, start.Map) : null)) is { } from && point.Map == from.Map && point.DistanceTo(from) > IdleRange)
        {
            _straights.Add($"({from.X:0}, {from.Y:0}) 到 ({point.X:0}, {point.Y:0})");
        }
    }

    private void AddLost()
    {
        Flush(true);
        AddHandoff($"录制时从这里开始定位不到自己在哪，这一段没有录下路线。请走到下一段的起点，再接着跑{DescribeActions(_lostActions)}");
        _lostActions.Clear();
    }

    private void EndIdle((TrackPoint Point, double T)? idle, double until, bool isBeginning)
    {
        // AI 停下来想的时间不算，没有 AI 在操控时才可能是人在解谜
        if (idle is { } since && !isBeginning && _ai.GetUnattended(since.T, until) is >= IdleSeconds and var seconds)
        {
            Flush(true);
            AddHandoff($"录制时在这里停了约 {seconds:0} 秒，可能是在解谜或操作机关。看画面处理好再接着跑；没有要做的就直接接着跑");
        }
    }

    /// <summary>交互提示消失后人一动不动，说明按了交互键；还在往前滑的是路过。AI 在操控时，按没按看它的动作</summary>
    private bool IsInteraction(int i, (bool IsWorld, int Start, int End) run)
    {
        if (_presses.ContainsKey(i))
        {
            return true;
        }

        if (!IsPromptGone(i, run))
        {
            return false;
        }

        var after = _samples[(i + 1)..Math.Min(run.End, i + 4)].Select(PointOf).OfType<TrackPoint>().ToList();
        if (after.Count < 2)
        {
            (_ai.IsAttended(_samples[i].T) ? _passedPrompts : _unsureInteractions).Add(_samples[i].Prompt!);
            return false;
        }

        var isStill = after.All(x => x.DistanceTo(after[0]) < 0.3 && (PointOf(_samples[i]) is not { } at || x.DistanceTo(at) < 3));
        if (isStill && _ai.IsAttended(_samples[i].T))
        {
            _passedPrompts.Add(_samples[i].Prompt!);
            return false;
        }

        return isStill;
    }

    /// <summary>交互提示到这个样本为止，后面不见了</summary>
    private bool IsPromptGone(int i, (bool IsWorld, int Start, int End) run) =>
        i - 1 >= run.Start && i + 2 < run.End && _samples[i].Prompt is not null && _samples[i - 1].Prompt is not null
        && _samples[i + 1].Prompt is null && _samples[i + 2].Prompt is null;

    /// <summary>处理离开大世界的一段：剧情、传送、界面、秘境</summary>
    /// <param name="run">这一段</param>
    /// <param name="worldEnd">回到大世界后到哪个样本为止，不含在内。没有再回来时为 null</param>
    private void PassGap((bool IsWorld, int Start, int End) run, int? worldEnd)
    {
        var gap = _samples[run.Start..run.End];
        var scenes = gap.Select(x => x.Scene).ToHashSet();
        var promptAt = Enumerable.Range(Math.Max(0, run.Start - 3), Math.Min(3, run.Start)).LastOrDefault(x => _samples[x].Prompt is not null && IsWorld(_samples[x]), -1);
        var isInteracted = (promptAt >= 0 && promptAt == _interactedAt) || IsJustPressed(promptAt, run.Start);
        promptAt = isInteracted || IsOpenedByAction(run.Start) ? -1 : promptAt;
        var prompt = promptAt >= 0 ? GetPrompt(promptAt) : isInteracted ? null : GetUnseenPrompt(_samples[run.Start].T);
        // 画面淡入时界面会一闪认不出，那几个样本没有位置，跳过去接着找
        var landing = _samples[run.End..Math.Min(worldEnd ?? run.End, run.End + 20)].Select(PointOf).FirstOrDefault(x => x is not null);
        var isMoved = _last is { } last && landing is { } to && last.Point.DistanceTo(to) > JumpDistance;

        if (scenes.Contains(FrameScenes.Defeated))
        {
            Flush(true);
            AddHandoff($"录制时角色在这里倒下了。请看画面，复活后走到下一段路线的起点再接着跑{DescribeActions(run)}");
        }
        else if (scenes.Contains(FrameScenes.Domain))
        {
            StepInto(promptAt);
            Flush(true);
            AddInteract(prompt, promptAt);
            AddHandoff($"录制时从这里进了秘境，秘境里没有坐标，录不了路线。请在里面做完，出来后再接着跑{DescribeActions(run)}");
        }
        else if (PassOperations(run, scenes, promptAt, prompt, isInteracted, worldEnd is not null))
        {
            if (scenes.Contains(FrameScenes.Map) && isMoved)
            {
                AddTeleport(landing, run);
            }
        }
        else if (scenes.Contains(FrameScenes.Dialog))
        {
            StepInto(promptAt);
            Flush(true);
            // 没有看到提示，是走进某个地方就触发的
            if (!isInteracted && string.IsNullOrWhiteSpace(prompt) && _steps.Count > 0 && _steps[^1].Kind == GameActionKinds.Path)
            {
                _steps[^1] = _steps[^1] with { Until = new AiScriptCondition { Scene = FrameScenes.Dialog } };
            }

            AddInteract(prompt, promptAt);
            AddTalk(gap, isInteracted);
            if (scenes.Contains(FrameScenes.Map) && isMoved)
            {
                AddTeleport(landing, run);
            }
        }
        else if (scenes.Contains(FrameScenes.Map) && (isMoved || scenes.Contains(FrameScenes.Loading) || FindTeleportAction(run) is not null))
        {
            DropDeadEnd(run, landing);
            Flush(false);
            AddTeleport(landing, run);
        }
        else if (scenes.Contains(FrameScenes.Menu) && prompt is not null)
        {
            StepInto(promptAt);
            Flush(true);
            AddInteract(prompt, promptAt);
            AddHandoff("录制时在这里打开了一个界面，可能要提交道具或做选择。请处理好并关掉界面，再接着跑");
        }
        else if (!scenes.Contains(FrameScenes.Map) && !scenes.Contains(FrameScenes.Menu) && worldEnd is not null && (prompt is not null || isMoved))
        {
            // 过场动画，或走进了另一块区域
            Flush(true);
            AddInteract(prompt, promptAt);
            _steps.Add(new GameAction { Kind = GameActionKinds.Wait, Seconds = 2 });
            _steps.Add(WaitForWorld());
        }

        if (isMoved)
        {
            // 走到这里路线还没断的，是只看到一个界面，没看出怎么过去的
            if (HasTrack)
            {
                BreakTrack();
            }

            _last = null;
        }
    }
}
