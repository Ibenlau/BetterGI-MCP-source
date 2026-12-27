using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// AI 跑图时，把控制口的动作和看到的画面对上。走路、转头、看地图这些只是为了找路，结果已经在坐标里，不写；
/// 坐标表达不了的（技能、机关、射箭、并列提示的切换）补进步骤；对不上、照做也做不准的写成交接。
/// 时间线上没有控制口动作时，这里什么都不做
/// </summary>
internal sealed partial class RecordingBuilder
{
    /// <summary>在同一处动手超过这么多次，多半是在解谜，照着重放不一定解得开</summary>
    private const int MaxSpotActions = 5;

    /// <summary>手动一下一下打时，两次出手之间可能想这么久</summary>
    private const double FightPauseSeconds = 20;

    /// <summary>离开又回到这么近，算回到原处；中间要走出去过这么远，才算白走了一趟</summary>
    private const double PacingReturn = 0.5;

    private const double PacingStep = 1;

    /// <summary>站在这个范围里算没动过地方，镜头还是原来那样</summary>
    private const double SpotRange = 2;

    private readonly AiActionLog _ai = new(events);

    /// <summary>样本的编号对应 AI 在这一刻按的交互键，提示跟着变了的才算</summary>
    private readonly Dictionary<int, AiAction> _presses = [];

    /// <summary>要补进步骤的动作，和做的时候是第几个样本。超过一个的是同一处的一串，写成交接</summary>
    private Queue<(int At, IReadOnlyList<AiAction> Actions)> _keyActions = [];

    /// <summary>没有坐标时做的事，走不到那里，只能写进交接</summary>
    private readonly List<AiAction> _lostActions = [];

    /// <summary>AI 按了交互键，提示却没变</summary>
    private readonly SortedSet<string> _idlePresses = new(StringComparer.Ordinal);

    /// <summary>AI 没按交互键，提示自己不见了</summary>
    private readonly SortedSet<string> _passedPrompts = new(StringComparer.Ordinal);

    /// <summary>上一个补进来的动作：写到第几步、做的时刻、谁做的、朝哪</summary>
    private (int Step, double T, int? Slot, double? Yaw) _lastKey;

    /// <summary>上一次照着射的箭，镜头从那时起是知道的</summary>
    private double _lastAim = -1;

    /// <summary>连着几箭都写不出来时，合成一次交接</summary>
    private (int Step, List<string> Shots) _handedShots = (-1, []);

    /// <summary>把动作和样本对上，要在认出打架之后</summary>
    private void MatchActions(IReadOnlyList<(int Start, int End)> fights)
    {
        var found = new List<(int At, AiAction Action)>();
        foreach (var action in _ai.Completed)
        {
            if (action.Kind == GameActionKinds.Interact)
            {
                MatchPress(action);
            }
            else if (action.Kind is GameActionKinds.Cast or GameActionKinds.Attack or GameActionKinds.UseSpecial or GameActionKinds.AimShot or GameActionKinds.SetTime
                && FindSample(action.PressedAt) is >= 0 and var at && IsWorld(_samples[at]) && !fights.Any(x => x.Start <= at && at <= x.End))
            {
                // 打怪时出的手已经算在战斗里
                found.Add((at, action));
            }
        }

        _keyActions = new Queue<(int, IReadOnlyList<AiAction>)>(GroupBySpot(found));
    }

    /// <summary>同一处动手太多次的合成一项</summary>
    private IEnumerable<(int, IReadOnlyList<AiAction>)> GroupBySpot(List<(int At, AiAction Action)> found)
    {
        for (int start = 0, end; start < found.Count; start = end)
        {
            var spot = PointOf(_samples[found[start].At]);
            end = start + 1;
            while (end < found.Count && found[start].Action.Kind != GameActionKinds.SetTime && found[end].Action.Kind != GameActionKinds.SetTime
                && spot is { } from && PointOf(_samples[found[end].At]) is { } to && to.DistanceTo(from) <= ArenaRange)
            {
                end++;
            }

            var group = found[start..end];
            if (group.DistinctBy(x => x.Action.Call).Count() > MaxSpotActions)
            {
                yield return (group[0].At, group.Select(x => x.Action).ToList());
                continue;
            }

            foreach (var (at, action) in group)
            {
                yield return (at, [action]);
            }
        }
    }

    /// <summary>这一刻最近的样本，前面没有时为 -1</summary>
    private int FindSample(double time)
    {
        var (low, high) = (0, _samples.Length);
        while (low < high)
        {
            var middle = (low + high) / 2;
            (low, high) = _samples[middle].T <= time ? (middle + 1, high) : (low, middle);
        }

        return low - 1;
    }

    /// <summary>这一刻是什么画面，前面没有样本时为 null</summary>
    private string? GetSceneAt(double time) => FindSample(time) is >= 0 and var at ? _samples[at].Scene : null;

    /// <summary>找按下交互键后提示变了的那一刻。没变的是没按上，不写进步骤</summary>
    private void MatchPress(AiAction press)
    {
        var (from, to) = (Math.Max(0, FindSample(press.From)), FindSample(press.End));
        var found = Enumerable.Range(from, Math.Max(0, to - from + 1)).Where(x => !_presses.ContainsKey(x) && IsPromptChanged(x)).ToList();
        if (found.Count > 0)
        {
            _presses[found.MinBy(x => Math.Abs(_samples[x].T - press.PressedAt - 0.3))] = press;
        }
        else if (to >= 0 && _samples[from..(to + 1)].All(IsWorld) && _samples[to].Prompt is { Length: > 0 } prompt)
        {
            _idlePresses.Add(prompt);
        }
    }

    /// <summary>还在大世界里，提示从这个样本之后没了，或换成了别的。空的是没认出字，不算变了</summary>
    private bool IsPromptChanged(int i)
    {
        var after = _samples.Skip(i + 1).Take(2).TakeWhile(IsWorld).ToList();
        return IsWorld(_samples[i]) && _samples[i].Prompt is { } prompt && after.Count > 0
            && after.All(x => x.Prompt is null || (x.Prompt.Length > 0 && prompt.Length > 0 && TalkActions.Similarity(x.Prompt, prompt) < 0.5));
    }

    /// <summary>按下交互键时提示上写的什么。这一刻没认出字的，看前面认出来的，再没有就用 AI 说的</summary>
    private string GetPrompt(int i)
    {
        var prompt = _samples[i].Prompt!;
        if (prompt.Trim().Length > 0 || !_presses.TryGetValue(i, out var press))
        {
            return prompt;
        }

        for (var before = i; before >= 0 && IsWorld(_samples[before]) && _samples[before].Prompt is { } shown; before--)
        {
            if (shown.Trim().Length > 0)
            {
                return shown;
            }
        }

        return press.Action.Prompt ?? string.Empty;
    }

    /// <summary>AI 按了交互键才离开大世界，提示却没看到时，也要写上交互。已经写过的为 null</summary>
    private string? GetUnseenPrompt(double time) =>
        _ai.Completed.FirstOrDefault(x => x.Kind == GameActionKinds.Interact && x.From <= time && time <= x.End) is { } press && !_presses.ContainsValue(press)
            ? press.Action.Prompt ?? string.Empty
            : null;

    /// <summary>几条提示并列时，AI 滚动选过哪一条</summary>
    /// <param name="at">按下交互键的样本</param>
    /// <param name="prompt">按的是哪一条</param>
    /// <returns>滚动之前显示的是哪一条，和一共滚了几格，向上为正。没滚过时为要按的那条和 0</returns>
    private (string Shown, int Clicks) FindSwitch(int at, string prompt)
    {
        if (at < 0 || !_ai.Any)
        {
            return (prompt, 0);
        }

        var first = at;
        // 上一次交互之前滚的，已经写过了
        while (first - 1 > _interactedAt && IsWorld(_samples[first - 1]) && _samples[first - 1].Prompt is not null)
        {
            first--;
        }

        var scrolls = _ai.GetCompleted(_samples[first].T, _samples[at].T).Where(x => x.Kind == GameActionKinds.Scroll).ToList();
        var clicks = scrolls.Sum(x => (x.Action.Direction == "up" ? 1 : -1) * (x.Action.Clicks ?? 1));
        return clicks == 0
            ? (prompt, 0)
            : (_samples[first..(Math.Max(first, FindSample(scrolls[0].From)) + 1)].Select(x => x.Prompt!.Trim()).LastOrDefault(x => x.Length > 0) ?? string.Empty, clicks);
    }

    /// <summary>对话里 AI 选的是哪一项：点的看点在哪一项上，按交互键的是高亮的那一项。不是 AI 选的为 null</summary>
    /// <param name="last">选项消失前的最后一个样本</param>
    private string? GetAiChoice(RecordSample last) =>
        _ai.Completed.Where(x => x.Kind is GameActionKinds.ClickUi or GameActionKinds.Interact && x.End >= last.T && x.End - last.T <= 2.5)
            .Select(x => x.Kind == GameActionKinds.Interact ? last.Prompt : DialogOptions.FindAt(last.Options ?? [], x.Action.X!.Value, x.Action.Y!.Value)?.Text)
            .FirstOrDefault();

    /// <summary>加上走到的一点。AI 找路时常在原地走两步又退回来，回到原处时把中间的去掉</summary>
    private void AddPoint(TrackPoint point)
    {
        if (_ai.Any && point.Motion is null)
        {
            var isAway = false;
            for (var i = _track.Count - 1; i >= 0 && _track[i].Motion is null && _track[i].DistanceTo(point) <= IdleRange; i--)
            {
                isAway |= _track[i].DistanceTo(point) >= PacingStep;
                if (isAway && _track[i].DistanceTo(point) < PacingReturn)
                {
                    _track.RemoveRange(i + 1, _track.Count - i - 1);
                    break;
                }
            }
        }

        _track.Add(point);
    }

    /// <summary>离开大世界，是因为刚才已经写过的那次交互。提示不见了一小会儿才进剧情，或并排的提示还在</summary>
    private bool IsJustPressed(int promptAt, int start) =>
        promptAt <= _interactedAt && _presses.ContainsKey(_interactedAt) && _samples[start].T - _samples[_interactedAt].T <= PauseSeconds
        && GetUnseenPrompt(_samples[start].T) is null;

    /// <summary>界面是 AI 用别的动作打开的，不是按交互键：旁边刚好有提示不算</summary>
    private bool IsOpenedByAction(int start) =>
        FindAction(start, GameActionKinds.Interact) is null
        && FindAction(start, GameActionKinds.Open, GameActionKinds.Back, GameActionKinds.SetTime, GameActionKinds.Teleport) is not null;

    /// <summary>这一刻正在做的动作</summary>
    private AiAction? FindAction(int at, params string[] kinds) => _ai.All.FirstOrDefault(x => kinds.Contains(x.Kind) && x.From <= _samples[at].T && _samples[at].T <= x.End);

    /// <summary>有一段时间不知道自己在哪，路线断了</summary>
    private bool IsLost(double from, double to, TrackPoint? point = null) => _lostActions.Count > 0 || (to - from > LostSeconds && !IsJustThinking(from, to, point));

    /// <summary>AI 停在原地想的时候认不出位置，前后又在一处，路线没有断</summary>
    private bool IsJustThinking(double from, double to, TrackPoint? point = null) =>
        _ai.Any && !_ai.IsMoving(from, to) && _ai.GetUnattended(from, to) < LostSeconds
        && (point is not { } at || _last is not { } last || last.Point.DistanceTo(at) <= IdleRange);

    /// <summary>到这个样本为止的动作写成步骤。打怪时做的已经算在战斗里，不在这里面</summary>
    /// <param name="i">到第几个样本</param>
    /// <param name="isLocated">知不知道自己在哪</param>
    private void PassKeyActions(int i, bool isLocated)
    {
        while (_keyActions.TryPeek(out var next) && next.At <= i)
        {
            _keyActions.Dequeue();
            if (!isLocated && !IsNearLast(next.At))
            {
                _lostActions.AddRange(next.Actions);
                continue;
            }

            Flush(true);
            AddKeyAction(next.Actions, next.At);
        }
    }

    /// <summary>这一刻认不出位置，但还在刚才认出的地方</summary>
    private bool IsNearLast(int i) => _last is { } last && (_samples[i].T - last.T <= FlickerSeconds || IsJustThinking(last.T, _samples[i].T));

    /// <summary>认不出位置时按的交互键：还在刚才的地方就照写，不然走不到那里，写进交接</summary>
    private void PassPress(AiAction press, int i)
    {
        if (IsNearLast(i))
        {
            AddInteract(i);
        }
        else
        {
            _lostActions.Add(press);
        }
    }

    private void AddKeyAction(IReadOnlyList<AiAction> actions, int at)
    {
        var action = actions[0];
        if (actions.Count > 1)
        {
            AddHandoff($"录制时 AI 在这里连着动手了很多次（{AiActionLog.Summarize(actions)}），多半是在解谜，照着做不一定解得开。请看画面处理好，再接着跑");
        }
        else if (action.Kind == GameActionKinds.SetTime)
        {
            AddHandoff($"录制时 AI 在这里把游戏时间调到了 {action.Action.Hour:00}:{action.Action.Minute ?? 0:00}，脚本里不能调时间。请先调好（set_time），再接着跑");
        }
        else if (action.IsAfterMove)
        {
            AddHandoff($"录制时 AI 在这附近边走边{AiActionLog.Summarize(actions)}，看不准是站在哪里做的。请看画面处理好，再接着跑");
        }
        else if (action.Kind != GameActionKinds.AimShot)
        {
            AddSkill(action, at);
        }
        else if (PlanAim(action, at) is { } steps)
        {
            _steps.AddRange(steps);
            _steps.Add(action.Action with { FrameId = null, Notes = [] });
            _lastAim = action.End;
        }
        else
        {
            HandOffShot(action, at);
        }
    }

    /// <summary>技能、普攻、特殊动作：转到录制时的朝向，换上录制时的角色再做</summary>
    private void AddSkill(AiAction action, int at)
    {
        var (slot, yaw) = (action.Kind == GameActionKinds.UseSpecial ? null : _samples[at].Slot, GetYaw(at));
        var isNext = _lastKey.Step == _steps.Count && _steps.Count > 0;
        // 按得太快，前一个动作还没做完，后面的会被吞掉
        if (isNext && Math.Round(Math.Min(2, action.PressedAt - _lastKey.T), 1) is >= 0.2 and var pause)
        {
            _steps.Add(new GameAction { Kind = GameActionKinds.Wait, Seconds = pause });
        }

        if (yaw is not null && !(isNext && _lastKey.Yaw is { } before && Math.Abs(CameraActions.Normalize(yaw.Value - before)) <= 3))
        {
            _steps.Add(new GameAction { Kind = GameActionKinds.Look, YawDeg = Math.Round(yaw.Value) });
        }

        if (slot is not null && !(isNext && _lastKey.Slot == slot))
        {
            _steps.Add(new GameAction { Kind = GameActionKinds.SwitchCharacter, Slot = slot });
        }

        _steps.Add(action.Action with { FrameId = null, Notes = [] });
        _lastKey = (_steps.Count, action.PressedAt + (action.Action.Seconds ?? 0), slot, yaw);
        if (action.Action.Target == "gadget")
        {
            Warn("路上用了小道具，回放前要装备同一个。");
        }
        else if (action.Kind == GameActionKinds.Cast)
        {
            var name = header.Party.FirstOrDefault(x => x.Slot == slot)?.Name;
            Warn($"路上不打怪时用了{name ?? "队里角色"}的技能，可能是用来解机关的。换了队伍时，要让同一个位置上的角色有同样的元素。");
        }
    }

    /// <summary>
    /// 射箭前镜头要和录制时一样。朝向能从小地图读；俯仰读不出来，只能从上一次加载画面算起（那时镜头会回正），
    /// 把这之后动过俯仰的动作照做一遍。在别处对准过目标的，不知道抬了多少，算不出来
    /// </summary>
    /// <returns>射箭前的几步，算不出来时为 null</returns>
    private List<GameAction>? PlanAim(AiAction aim, int at)
    {
        if (PointOf(_samples[at]) is not { } spot)
        {
            return null;
        }

        var arrived = at;
        while (arrived > 0 && IsWorld(_samples[arrived - 1]) && (PointOf(_samples[arrived - 1]) is not { } point || point.DistanceTo(spot) <= SpotRange))
        {
            arrived--;
        }

        var level = Array.FindLastIndex(_samples, at, x => x.Scene == FrameScenes.Loading);
        var isAfterAim = _lastAim >= _samples[arrived].T;
        if (level < 0 && !isAfterAim)
        {
            return null;
        }

        var since = isAfterAim ? _lastAim : _samples[level].T;
        var steps = new List<GameAction>();
        var pitch = 0d;
        // 加载时做的传送之类，落地后镜头已经回正，不算
        foreach (var action in _ai.All.Where(x => x.End > since && x.End <= aim.From && x.ChangesPitch))
        {
            var isHere = action.PressedAt >= _samples[arrived].T;
            if (!action.IsCompleted || action.Kind is not (GameActionKinds.Look or GameActionKinds.LookAt) || (!isHere && action.Kind == GameActionKinds.LookAt))
            {
                return null;
            }

            if (action.Kind == GameActionKinds.Look)
            {
                pitch += action.Action.PitchDeg!.Value;
                continue;
            }

            if (!AddLook(FindSample(action.PressedAt)))
            {
                return null;
            }

            steps.Add(action.Action with { FrameId = null, Notes = [] });
        }

        return AddLook(at) ? steps : null;

        bool AddLook(int sample)
        {
            if (GetYaw(sample) is not { } yaw || Math.Abs(pitch) > 90)
            {
                return false;
            }

            steps.Add(new GameAction { Kind = GameActionKinds.Look, YawDeg = Math.Round(yaw, 1), PitchDeg = pitch == 0 ? null : pitch });
            pitch = 0;
            return true;
        }
    }

    private void HandOffShot(AiAction aim, int at)
    {
        var target = aim.Action is { X: { } x, Y: { } y } ? $"射画面上的 ({x}, {y})" : "射正前方";
        var shot = GetYaw(at) is { } yaw ? $"镜头朝 {yaw:0}° {target}" : target;
        var isNext = _handedShots.Step >= 0 && _handedShots.Step == _steps.Count - 1;
        _handedShots = isNext ? _handedShots : (_steps.Count, []);
        _handedShots.Shots.Add(shot);
        if (isNext)
        {
            _steps.RemoveAt(_steps.Count - 1);
        }

        AddHandoff(Cut($"录制时 AI 在这里瞄准射箭，但不知道当时镜头抬了多高，照着射会偏。请看画面对准目标射完，再接着跑。当时：{string.Join("；", _handedShots.Shots)}", 300));
    }

    /// <summary>这一刻镜头朝哪，这一帧没读到时看前面两秒内的</summary>
    private double? GetYaw(int at)
    {
        for (var i = at; i >= 0 && _samples[at].T - _samples[i].T <= 2; i--)
        {
            if (_samples[i].Yaw is { } yaw)
            {
                return yaw;
            }
        }

        return null;
    }

    /// <summary>
    /// 加上 AI 打的架。明确开了自动战斗、当时又看得到敌人的，几下打完也算；一下一下手动打的，中间想的时候血条会断，连成一场。
    /// 看不到敌人时开的自动战斗是空打，不写
    /// </summary>
    private List<(int Start, int End)> AddActionFights(List<(int Start, int End)> fights)
    {
        if (!_ai.Any)
        {
            return fights;
        }

        foreach (var action in _ai.Completed.Where(x => x.Kind is GameActionKinds.Fight or GameActionKinds.Cast or GameActionKinds.Attack or GameActionKinds.AimShot))
        {
            var (from, to) = (Math.Max(0, FindSample(action.PressedAt)), FindSample(action.End));
            var first = Enumerable.Range(from, Math.Max(0, to - from + 1)).FirstOrDefault(x => _samples[x].Enemies > 0 && IsWorld(_samples[x]), -1);
            // 用技能时远处刚好有怪的不算，血条少了才是在打它
            if (first >= 0 && (action.Kind == GameActionKinds.Fight || _samples.Skip(to).Take(8).Any(x => IsWorld(x) && x.Enemies < _samples[first].Enemies)))
            {
                fights.Add((first, to));
            }
        }

        var result = new List<(int Start, int End)>();
        foreach (var fight in fights.OrderBy(x => x.Start).ThenBy(x => x.End))
        {
            if (result.Count > 0 && (fight.Start <= result[^1].End || IsSameFight(result[^1].End, fight.Start)))
            {
                result[^1] = result[^1] with { End = Math.Max(result[^1].End, fight.End) };
            }
            else
            {
                result.Add(fight);
            }
        }

        return result;

        bool IsSameFight(int end, int start) =>
            _samples[start].T - _samples[end].T <= FightPauseSeconds && _ai.IsAttended(_samples[end].T)
            && PointOf(_samples[end]) is { } from && PointOf(_samples[start]) is { } to && from.DistanceTo(to) <= ArenaRange
            && Enumerable.Range(end, start - end).All(x => IsWorld(_samples[x]) && _samples[x].Motion != FrameMotions.Climb && !IsPromptChanged(x));
    }
}
