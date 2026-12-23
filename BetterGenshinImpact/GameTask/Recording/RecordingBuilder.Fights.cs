using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Observation;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 从敌人血条看出哪几段在打架
/// </summary>
internal sealed partial class RecordingBuilder
{
    /// <summary>血条持续出现、人又没有走远的，是在打架；只是从敌人旁边跑过的不算。爬墙时打不了，爬之前和爬上去以后分开算</summary>
    private List<(int Start, int End)> FindFights()
    {
        var fights = new List<(int Start, int End)>();
        foreach (var i in Enumerable.Range(0, _samples.Length).Where(x => _samples[x].Enemies > 0 && IsWorld(_samples[x]) && _samples[x].Motion != FrameMotions.Climb))
        {
            if (fights.Count > 0 && _samples[i].T - _samples[fights[^1].End].T < 6 && !HasClimb(fights[^1].End, i))
            {
                fights[^1] = fights[^1] with { End = i };
            }
            else
            {
                fights.Add((i, i));
            }
        }

        return fights.Select(Trim).OfType<(int, int)>().ToList();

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
