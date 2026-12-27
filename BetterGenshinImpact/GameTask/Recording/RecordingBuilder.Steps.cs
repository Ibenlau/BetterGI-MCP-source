using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 把认出来的事写成步骤和路线，最后分成脚本包
/// </summary>
internal sealed partial class RecordingBuilder
{
    private const string UnknownTeleport = "录制时在这里用地图传送了，但没认出去的是哪个传送点。请传送到下一段路线的起点，再接着跑";

    private void AddTeleport(TrackPoint? landing, (bool IsWorld, int Start, int End) run)
    {
        // 上一次传送没认出来，还没走路就又传送了：只要到得了这一次的地方就行
        if (!HasTrack && _steps.Count > 0 && _steps[^1] is { Kind: GameActionKinds.Handoff, Message: UnknownTeleport } or { Kind: GameActionKinds.Teleport })
        {
            _steps.RemoveAt(_steps.Count - 1);
        }

        if (landing is { } at && findTeleport(at, LandingRange) is { } teleport)
        {
            _teleport = teleport with { Map = at.Map };
        }
        else if (FindTeleportAction(run) is { } action)
        {
            _steps.Add(action);
            _last = null;
        }
        else
        {
            AddHandoff(UnknownTeleport);
        }

        StartSegment(run.End);
    }

    private void PassEvents(double until)
    {
        while (_stageChanges.TryPeek(out var change) && change.T <= until)
        {
            _stageChanges.Dequeue();
            if (HasTrack)
            {
                Flush(false);
            }

            EnterStage(change.Quest);
            _steps.Add(new GameAction
            {
                Kind = GameActionKinds.WaitFor,
                Until = new AiScriptCondition { Text = QuestText.GetKeyword(change.Quest), Region = QuestText.Region },
                Seconds = 8,
                OnTimeout = "continue",
                Label = Cut($"任务阶段：{_stage}", 40)
            });
        }

        while (_marks.TryPeek(out var mark) && mark.T <= until)
        {
            AddMark(_marks.Dequeue());
        }
    }

    private void EnterStage(string quest)
    {
        _stage = QuestText.GetTitle(quest);
        _stages.Add(_stage);
    }

    private void AddMark(RecordEvent mark)
    {
        Flush(true);
        AddHandoff(string.IsNullOrWhiteSpace(mark.Message) ? "录制时在这里做了标记，需要看画面处理" : Cut(mark.Message.Trim(), 300));
    }

    /// <summary>在这个样本按了交互键</summary>
    private void AddInteract(int at)
    {
        StepInto(at);
        Flush(true);
        AddInteract(GetPrompt(at), at);
        _interactedAt = at;
    }

    /// <param name="prompt">提示上写的什么，没有交互时为 null</param>
    /// <param name="at">按下时是第几个样本，不知道时为负数</param>
    private void AddInteract(string? prompt, int at)
    {
        if (prompt is null)
        {
            return;
        }

        prompt = Cut(prompt.Trim(), 30);
        var (shown, clicks) = FindSwitch(at, prompt);
        if (shown.Length > 0)
        {
            _steps.Add(new GameAction { Kind = GameActionKinds.WaitFor, Until = new AiScriptCondition { Prompt = Cut(shown, 30) }, Seconds = 3, Nearby = true, OnTimeout = "continue" });
        }

        if (clicks != 0)
        {
            _steps.Add(new GameAction { Kind = GameActionKinds.Scroll, X = 500, Y = 500, Direction = clicks > 0 ? "up" : "down", Clicks = Math.Min(30, Math.Abs(clicks)) });
        }

        _steps.Add(new GameAction { Kind = GameActionKinds.Interact, Prompt = prompt.Length > 0 ? prompt : null });
    }

    /// <param name="gap">这段剧情</param>
    /// <param name="isInteracted">是不是前面已经交互过，例如开宝箱后接着进剧情</param>
    private void AddTalk(IReadOnlyList<RecordSample> gap, bool isInteracted)
    {
        var choices = GetChoices(gap);
        // 录的时候有对话，回放时没有就是没做成，停下来，不能当作跑完了
        _steps.Add(new GameAction { Kind = GameActionKinds.WaitFor, Until = new AiScriptCondition { Scene = FrameScenes.Dialog }, Seconds = 20, Nearby = !isInteracted });
        _steps.Add(new GameAction { Kind = GameActionKinds.Talk, Choices = choices.Count > 0 ? choices : null });
    }

    /// <summary>这段剧情里依次选了什么。选项消失的那一刻，光标在哪个选项上就是点了哪个；都不在时是按交互键选了高亮的那个</summary>
    private List<string> GetChoices(IReadOnlyList<RecordSample> gap)
    {
        var choices = new List<string>();
        for (var i = 0; i < gap.Count; i++)
        {
            var next = i + 1 < gap.Count && gap[i + 1].Scene == FrameScenes.Dialog ? gap[i + 1] : null;
            if (gap[i].Scene != FrameScenes.Dialog || gap[i].Prompt is null || next?.Prompt is not null)
            {
                continue;
            }

            // 最后一刻才移过去点的，光标要看后一个样本
            var clicked = new[] { next?.Cursor, gap[i].Cursor }
                .Select(x => x is [var left, var top] ? DialogOptions.FindAt(gap[i].Options ?? [], left, top) : null)
                .FirstOrDefault(x => x is not null);
            var choice = (GetAiChoice(gap[i]) ?? clicked?.Text ?? gap[i].Prompt!).Trim();
            if (choice.Length > 0 && choices.Count < 50)
            {
                choices.Add(Cut(choice, 60));
            }
        }

        return choices;
    }

    /// <summary>战斗写进路线，不单独成一步：落水、倒下时，地图追踪会从传送点重走一次</summary>
    /// <param name="end">打到第几个样本</param>
    private void AddFight(int end)
    {
        _needs.Add("fight");
        if (_track.Count > 0)
        {
            _legs.Add([.. _track]);
            _track.Clear();
        }
        else if (_ai.Any && !HasTrack)
        {
            // 没有坐标，不知道是在哪打的，只能就地打
            Flush(false);
            _steps.Add(new GameAction { Kind = GameActionKinds.Fight, Seconds = 30 });
        }

        StartSegment(end);
    }

    /// <summary>从这里开始爬到哪个样本为止，不是在爬时返回 null。几步就翻过去的矮坎不算，走路自己会翻</summary>
    private int? GetClimbEnd(int start, int limit)
    {
        var end = start;
        for (var i = start; i < limit && i - end <= 2; i++)
        {
            end = _samples[i].Motion == FrameMotions.Climb ? i : end;
        }

        return _samples[start].Motion == FrameMotions.Climb && end - start >= 3 ? end : null;
    }

    /// <summary>爬墙单独成一步：地图追踪只会把镜头转向下一个点，不一定正对着墙</summary>
    private void AddClimb(int start, int end, (bool IsWorld, int Start, int End) run)
    {
        if (IsGivenUp(start, end))
        {
            return;
        }

        var yaw = _samples[start..(end + 1)].FirstOrDefault(x => x.Yaw is not null)?.Yaw;
        if (yaw is null || FindTop(start, end, run) is not { } top)
        {
            // 要请人接手的，路线照样走到墙根
            Flush(true);
            AddHandoff($"录制时从这里爬了上去，但没读到{(yaw is null ? "镜头朝向" : "位置")}。请爬到上面，再接着跑");
            return;
        }

        var approach = DropFailedClimb(start, yaw.Value, TakeApproach());
        Flush(true);
        _needs.Add(FrameMotions.Climb);
        Warn("路线里有攀爬，换了体型不同的角色可能爬不上去。爬不上去时会停下，爬到上面再接着跑。");
        // 录制时可能是跳着爬的，按住前进会慢一些；还要留出被挡住时横挪的时间
        _steps.Add(new GameAction { Kind = GameActionKinds.Climb, YawDeg = Math.Round(yaw.Value), Top = ToMapPoint(top), Approach = approach, Seconds = Math.Min(180, Math.Round((_samples[end].T - _samples[start].T) * 3 + 25)) });
        _climbedTo = end;
    }

    /// <summary>爬到顶时在哪。爬的时候一直认不出位置的，看爬完和开始爬之前离得最近的一处，隔得太久的不算</summary>
    private TrackPoint? FindTop(int start, int end, (bool IsWorld, int Start, int End) run)
    {
        if (_samples[start..(end + 1)].Select(PointOf).LastOrDefault(x => x is not null) is { } top)
        {
            return top;
        }

        var (from, to) = (_samples[start].T, _samples[end].T);
        return _samples[run.Start..run.End]
            .Select(x => (Point: PointOf(x), Gap: x.T > to ? x.T - to : from - x.T))
            .Where(x => x.Point is not null && x.Gap <= PauseSeconds)
            .OrderBy(x => x.Gap).FirstOrDefault().Point;
    }

    /// <summary>取下爬墙前的最后一小段，路线走到这一段开头为止。滑翔落到墙上的不取</summary>
    /// <returns>依次经过的拐点，最后一个是墙根。没有走过来的一段时为 null</returns>
    private List<MapPoint>? TakeApproach()
    {
        var start = _track.Count - 1;
        while (start > 0 && _track[start].Motion is null && _track[start - 1].Motion is null && _track[start - 1].DistanceTo(_track[^1]) <= ClimbApproach)
        {
            start--;
        }

        if (start < 0 || start == _track.Count - 1)
        {
            return null;
        }

        var points = RouteCleaner.Thin(RouteCleaner.Clean(_track[start..], ApproachTolerance, ApproachStep).Select(ToMapPoint).ToList());
        _track.RemoveRange(start + 1, _track.Count - start - 1);
        return points;
    }

    /// <summary>刚爬上来的头几步写进爬墙那一步，路线从这几步之后开始</summary>
    private void TakeLeave()
    {
        if (_steps.Count == 0 || _steps[^1].Kind != GameActionKinds.Climb || _teleport is not null || !HasTrack)
        {
            return;
        }

        var track = _legs.Count > 0 ? _legs[0] : _track;
        var count = track.TakeWhile(x => x.Motion is null && x.DistanceTo(track[0]) <= ClimbLeave).Count();
        // 要在最后一点打怪的，留给路线
        count = _legs.Count > 0 ? Math.Min(count, track.Count - 1) : count;
        // 开头还在爬到顶的地方，回放时人已经走过了一点，再去踩等于掉头
        var top = _steps[^1].Top!;
        var points = RouteCleaner.Thin(RouteCleaner.Clean(track[..count], ApproachTolerance, ApproachStep)
            .SkipWhile(x => x.DistanceTo(x with { X = top.X, Y = top.Y }) < ApproachStep).Select(ToMapPoint).ToList());
        if (points.Count > 0)
        {
            _steps[^1] = _steps[^1] with { Leave = points };
            track.RemoveRange(0, count);
        }
    }

    private MapPoint ToMapPoint(TrackPoint point) => new(point.Map ?? header.MapName, Math.Round(point.X, 2), Math.Round(point.Y, 2));

    private bool HasTrack => _legs.Count > 0 || _track.Count > 0;

    /// <summary>刚出现提示就停下的，顺着走来的方向再往里走一点</summary>
    /// <param name="at">按下交互键前最后一个有提示的样本，没有时为负数</param>
    private void StepInto(int at)
    {
        if (at < 0 || _track.Count == 0)
        {
            return;
        }

        var first = at;
        while (first > 0 && _samples[first - 1].Prompt is not null && IsWorld(_samples[first - 1]))
        {
            first--;
        }

        var end = _track[^1];
        var from = _track.FindLastIndex(x => x.DistanceTo(end) >= PromptDepth);
        var missing = PromptDepth - (PointOf(_samples[first])?.DistanceTo(end) ?? PromptDepth);
        if (from >= 0 && missing > 0)
        {
            var ratio = missing / _track[from].DistanceTo(end);
            _track.Add(end with { X = end.X + (end.X - _track[from].X) * ratio, Y = end.Y + (end.Y - _track[from].Y) * ratio });
        }
    }

    private void AddHandoff(string message)
    {
        // AI 想的时候位置反复认错，会连着交接好几次一样的，中间没有别的步骤就只留一次
        if (!_ai.Any || _steps.Count == 0 || _steps[^1].Kind != GameActionKinds.Handoff || _steps[^1].Message != message)
        {
            _steps.Add(new GameAction { Kind = GameActionKinds.Handoff, Message = message });
        }
    }

    /// <summary>位置接不上了，前面的路线到此为止</summary>
    private void BreakTrack()
    {
        Flush(true);
        AddHandoff("录制时位置在这里突然变了，没看出是怎么过去的。请到下一段路线的起点，再接着跑");
    }

    private static GameAction WaitForWorld() => new() { Kind = GameActionKinds.WaitFor, Until = new AiScriptCondition { Scene = FrameScenes.World }, Seconds = 60 };

    private void Warn(string warning)
    {
        if (!_warnings.Contains(warning))
        {
            _warnings.Add(warning);
        }
    }

    /// <summary>把走过的轨迹写成一条路线</summary>
    /// <param name="isTarget">最后一点要不要走得很准：后面要交互、对话或交接时需要</param>
    private void Flush(bool isTarget)
    {
        TakeLeave();
        if (HasTrack && _steps.Count == 0 && _teleport is null)
        {
            var start = _legs.Count > 0 ? _legs[0][0] : _track[0];
            _teleport = findTeleport(start, StartRange) is { } nearby ? nearby with { Map = start.Map } : null;
            if (_teleport is null)
            {
                Warn($"开始录的地方不在传送点旁，回放前要先走到坐标 ({start.X:0}, {start.Y:0}) 附近。");
            }
        }

        var map = (_legs.Count > 0 ? _legs[0][0].Map : _track.Count > 0 ? _track[0].Map : _teleport?.Map) ?? header.MapName;
        var legs = _legs.Select(x => RouteCleaner.Clean(x)).ToList();
        var points = RouteCleaner.Clean(_track);
        _legs.Clear();
        _track.Clear();
        if (_teleport is null && legs.Count == 0 && (points.Count == 0 || points.All(x => x.DistanceTo(points[0]) < 2)))
        {
            return;
        }

        var positions = new JArray();
        if (_teleport is { } teleport)
        {
            positions.Add(ToPosition(teleport.X, teleport.Y, "teleport", null));
            _teleport = null;
        }

        foreach (var leg in legs)
        {
            AddPositions(leg, false);
            positions[positions.Count - 1]["action"] = "fight";
        }

        AddPositions(points, isTarget);

        var name = ToFileName($"{_paths.Count + 1:00}-{(_stage.Length > 0 ? _stage : "路线")}");
        _paths[name] = new JObject
        {
            ["info"] = new JObject
            {
                ["name"] = name,
                ["type"] = "collect",
                ["bgi_version"] = header.BgiVersion,
                ["map_name"] = map,
                ["map_match_method"] = header.MapMatchMethod
            },
            ["positions"] = positions
        }.ToString(Formatting.Indented);
        _steps.Add(new GameAction { Kind = GameActionKinds.Path, File = name, Label = _stage.Length > 0 ? Cut(_stage, 40) : null });
        return;

        void AddPositions(List<TrackPoint> track, bool isLastTarget)
        {
            for (var i = 0; i < track.Count; i++)
            {
                positions.Add(ToPosition(track[i].X, track[i].Y, isLastTarget && i == track.Count - 1 ? "target" : "path", track[i].Motion));
                if (track[i].Motion is { } motion)
                {
                    _needs.Add(motion);
                }
            }
        }
    }

    private static JObject ToPosition(double x, double y, string type, string? motion) => new()
    {
        ["x"] = Math.Round(x, 2),
        ["y"] = Math.Round(y, 2),
        ["type"] = type,
        ["move_mode"] = motion == FrameMotions.Glide ? "fly" : "walk"
    };

    private static string Cut(string text, int length) => text.Length > length ? text[..length] : text;

    /// <summary>去掉不能用在文件名里的符号</summary>
    internal static string ToFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return Cut(string.Concat(name.Select(x => invalid.Contains(x) ? ' ' : x)).Trim(' ', '.'), 34).Trim(' ', '.');
    }

    private List<RecordedScript> Split()
    {
        var parts = new List<List<GameAction>>();
        foreach (var step in _steps)
        {
            if (parts.Count == 0 || parts[^1].Count >= MaxSteps || (step.Kind == GameActionKinds.Path && parts[^1].Count(x => x.Kind == GameActionKinds.Path) >= MaxPaths))
            {
                parts.Add([]);
            }

            parts[^1].Add(step);
        }

        var info = GetInfo();
        return parts.Select((steps, i) => new RecordedScript(
            steps,
            steps.Where(x => x.File is not null).ToDictionary(x => x.File!, x => _paths[x.File!]),
            info,
            Describe(i, parts.Count))).ToList();
    }

    private RecordingInfo GetInfo()
    {
        if (_straights.Count > 0)
        {
            Warn($"有 {_straights.Count} 段认不出位置，路线直接连了过去，中间怎么走的没有录到，回放到这里要留意：{string.Join("；", _straights.Take(10))}。");
        }

        if (_unsureInteractions.Count > 0)
        {
            Warn($"有些地方认不出位置，看不出有没有按交互键，没有写进步骤，回放到附近要留意：{string.Join("、", _unsureInteractions.Take(10))}。");
        }

        WarnActions();
        var slot = _samples.Where(x => x.Slot is not null).GroupBy(x => x.Slot).MaxBy(x => x.Count())?.Key;
        return new RecordingInfo
        {
            RecordedAt = header.StartedAt,
            GameVersion = header.GameVersion,
            BgiVersion = header.BgiVersion,
            MapName = _samples.Where(x => x.Map is not null).GroupBy(x => x.Map).MaxBy(x => x.Count())?.Key ?? header.MapName,
            Seconds = _samples.Length > 0 ? Math.Round(_samples[^1].T) : 0,
            Stages = _stages.Count > 0 ? _stages : null,
            Party = header.Party.Count > 0 ? header.Party : null,
            MainCharacter = header.Party.FirstOrDefault(x => x.Slot == slot),
            Fighters = GetFighters(),
            Needs = _needs.Count > 0 ? _needs.ToList() : null,
            Warnings = _warnings.Count > 0 ? _warnings : null
        };
    }

    /// <summary>敌人血条还在时谁在场上。只闪过一下的是切人路过，不算</summary>
    private List<string>? GetFighters()
    {
        var slots = _samples.Where(x => x.Enemies > 0 && x.Slot is not null).GroupBy(x => x.Slot).Select(x => (Slot: x.Key, Count: x.Count())).ToList();
        var total = slots.Sum(x => x.Count);
        var names = slots.Where(x => x.Count >= total * 0.1).OrderByDescending(x => x.Count)
            .Select(x => header.Party.FirstOrDefault(p => p.Slot == x.Slot)?.Name).OfType<string>().ToList();
        return _needs.Contains("fight") && names.Count > 0 ? names : null;
    }

    private string Describe(int index, int count)
    {
        var start = index > 0 ? "接着上一段跑。" : _warnings.FirstOrDefault(x => x.StartsWith("开始录的地方", StringComparison.Ordinal)) ?? "从第一条路线的传送点开始。";
        var part = count > 1 ? $"第 {index + 1} 段，共 {count} 段。" : string.Empty;
        var stages = _stages.Count > 0 ? $"任务阶段：{string.Join(" → ", _stages.Distinct())}" : string.Empty;
        return Cut($"自动录制。{part}{start}{stages}", 500);
    }
}
