using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 从敌人血条看出哪几段在打架，写进路线
/// </summary>
internal sealed partial class RecordingBuilder
{
    /// <summary>还没走到的，按先后顺序</summary>
    private Queue<(int Start, int End)> _fights = [];

    /// <summary>最近写进路线的一场打到第几个样本，可能在下一段大世界里</summary>
    private int _foughtTo = -1;

    /// <summary>
    /// 血条持续出现、人又没有走远的，是在打架；只是从敌人旁边跑过的不算。爬墙时打不了，爬之前和爬上去以后分开算
    /// </summary>
    private List<(int Start, int End)> FindFights(List<(bool IsWorld, int Start, int End)> runs)
    {
        var fights = new List<(int Start, int End)>();
        foreach (var i in runs.Where(x => x.IsWorld).SelectMany(x => Enumerable.Range(x.Start, x.End - x.Start))
                     .Where(x => _samples[x].Enemies > 0 && IsWorld(_samples[x]) && _samples[x].Motion != FrameMotions.Climb))
        {
            if (fights.Count > 0 && _samples[i].T - _samples[fights[^1].End].T < 6 && !IsInterrupted(fights[^1].End, i) && !HasClimb(fights[^1].End, i))
            {
                fights[^1] = fights[^1] with { End = i };
            }
            else
            {
                fights.Add((i, i));
            }
        }

        return fights.Select(Trim).OfType<(int, int)>().ToList();

        // 中间进了剧情、传送走了、倒下了的，后面是另一场。放大招时画面会有一两秒认不出，打开地图或界面看一眼，人还在原处，都是同一场
        bool IsInterrupted(int from, int to) => runs.Any(x => !x.IsWorld && from < x.Start && x.Start < to
            && (_samples[x.Start..x.End].Any(y => y.Scene is FrameScenes.Dialog or FrameScenes.Loading or FrameScenes.Domain or FrameScenes.Defeated)
                || (PointOf(_samples[from]) is { } left && PointOf(_samples[to]) is { } back && IsJump(left, back, _samples[to].T - _samples[from].T))));

        bool HasClimb(int from, int to) => Enumerable.Range(from, to - from).Any(x => GetClimbEnd(x, to) is not null);

        (int Start, int End)? Trim((int Start, int End) fight)
        {
            var (start, end) = fight;
            var isNear = GetDistance(start) <= JumpDistance / 2;
            if (IsBystander(fight) || (isNear && GetSeconds(start) < 3))
            {
                return null;
            }

            // 只有最后在原地的那一段是在打，前面是跑过去、滑翔过去
            if (Enumerable.Range(start, end - start + 1).LastOrDefault(x => GetDistance(x) > ArenaRange, -1) is >= 0 and var outside)
            {
                start = outside + 1;
            }

            return start < end && GetSeconds(start) >= ArenaSeconds ? (start, end) : isNear ? fight : null;

            double GetDistance(int at) => PointOf(_samples[at]) is { } from && PointOf(_samples[end]) is { } to ? from.DistanceTo(to) : 0;

            double GetSeconds(int at) => _samples[end].T - _samples[at].T;
        }
    }

    /// <summary>在打架的写进路线</summary>
    /// <param name="i">现在是第几个样本</param>
    /// <param name="run">这一段大世界</param>
    /// <param name="lostSince">从什么时候起认不出位置，认得出时为 null</param>
    /// <returns>打到第几个样本，不在打时为 null</returns>
    private int? PassFight(int i, (bool IsWorld, int Start, int End) run, double? lostSince)
    {
        // 爬到顶之前就开打的，从现在算起；已经打完的不算
        (int Start, int End)? fight = null;
        while (_fights.TryPeek(out var next) && next.Start <= i)
        {
            fight = _fights.Dequeue();
        }

        if (fight is { } found && found.End >= i)
        {
            if (PointOf(_samples[i]) is { } arena)
            {
                CheckContinuity(arena, _samples[i].T, lostSince);
                _last = (arena, _samples[i].T);
                AddPoint(arena);
            }

            _foughtTo = found.End;
            AddFight(Math.Min(_foughtTo, run.End - 1));
        }
        else if (i > _foughtTo || _track.Count > 0 || !(_legs.Count > 0 || _steps is [.., { Kind: GameActionKinds.Fight }]))
        {
            // 同一场被大招动画隔开的，后半场不用再写，也不是在走路；中间写了别的就不是接着打
            return null;
        }

        var end = Math.Min(_foughtTo, run.End - 1);
        if (PointOf(_samples[end]) is { } left)
        {
            // 开打时认不出位置的，打完才知道已经换了地方
            CheckContinuity(left, _samples[end].T, null);
            _last = (left, _samples[end].T);
        }

        return end;
    }

    /// <summary>从头到尾站着没动、血条数没变，人一走开血条才不见，或者血条还在就进了剧情：那是受伤的同伴之类，不是在打</summary>
    private bool IsBystander((int Start, int End) fight)
    {
        var first = _samples[fight.Start];
        var at = PointOf(first);
        return _samples[fight.Start..(fight.End + 1)].Where(IsWorld).All(x => x.Enemies == first.Enemies && x.Slot == first.Slot && GetDistance(x) < 2)
               && (_samples.ElementAtOrDefault(fight.End + 1)?.Scene == FrameScenes.Dialog
                   || _samples.Skip(fight.End + 1).TakeWhile(IsWorld).Where(x => PointOf(x) is not null).Take(1).Any(x => GetDistance(x) >= 2));

        double GetDistance(RecordSample sample) => at is { } from && PointOf(sample) is { } to ? from.DistanceTo(to) : 0;
    }
}
