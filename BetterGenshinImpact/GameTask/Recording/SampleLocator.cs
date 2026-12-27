using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BetterGenshinImpact.GameTask.Observation;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 从存好的小地图认出每个样本在哪。边录边认也行，录完再从头认也行，结果一样，认得慢只是晚一点认完。
/// 一时认不出的先记下，前后有一处认出来了，再从那里一张挨一张往两头认，比每张都拿整张地图认快得多，也不会漏掉中间走过的路。
/// 一直认不出时换别的地图试。用完要释放，自己加载的地图才会放掉
/// </summary>
/// <param name="maps">地图名称，第一张先用，其余认不出时才试</param>
/// <param name="open">加载一张地图，第一次用到时才调用</param>
/// <param name="miniMaps">存着的小地图</param>
/// <param name="logger">日志</param>
/// <param name="cancellation">不认了，正在认的那一张认完就停</param>
internal sealed class SampleLocator(IReadOnlyList<string> maps, Func<string, GameLocator> open, MiniMapStore miniMaps, ILogger logger, CancellationToken cancellation = default) : IDisposable
{
    /// <summary>连着这么多张都接不上（约 10 秒），人多半已经走出能认的范围</summary>
    private const int MaxMisses = 40;

    /// <summary>连着这么多秒认不出，就换别的地图试；还不行就隔得越来越久再试。加载和匹配一张地图都要好几秒</summary>
    private const double OtherMapsAfter = 10;

    private const double MaxOtherMapsInterval = 60;

    /// <summary>换地图时，前后各看这么多张对不对得上</summary>
    private const int CheckReach = 20;

    private const int MinCheckHits = 8;

    private const double MinCheckMove = 5;

    /// <summary>录完以后补认时，每隔几张拿整张地图认一次。先稀后密，最密一秒一次</summary>
    private static readonly int[] SweepSteps = [32, 16, 8, 4];

    /// <summary>补认时最多给这么多段换地图试，长的先试</summary>
    private const int MaxOtherMapsBlocks = 10;

    /// <summary>补认最多拿整张地图认这么多次，一次两秒多</summary>
    private const int MaxSweeps = 600;

    private readonly Dictionary<string, GameLocator?> _opened = [];

    /// <summary>认出过位置的地图</summary>
    private readonly List<GameLocator> _used = [];

    private readonly List<RecordPosition> _positions = [];

    /// <summary>上次认出位置以后，一直没认出来的样本。补上了的换成 null</summary>
    private readonly List<RecordSample?> _unknown = [];

    /// <summary>两头都接不上的，一段一段留到最后补认</summary>
    private readonly List<List<RecordSample?>> _leftover = [];

    private GameLocator? _current;
    private bool _hasSeenSlot;
    private double? _lostSince;
    private double _nextOtherMaps;

    /// <summary>认出来的位置，全部认完再取</summary>
    internal IReadOnlyList<RecordPosition> Positions => _positions;

    /// <summary>补认时还有几处要试</summary>
    internal int Remaining { get; private set; }

    /// <summary>样本都给完了，还有没认出来的，要 <see cref="Complete"/> 补认</summary>
    internal bool HasLeftover => _leftover.Count > 0 || _unknown.Any(x => x is not null);

    /// <summary>有地图没加载成，还有一段怎么都认不出，可能就在那张地图上。全部认完再看</summary>
    internal bool IsMapMissing => _opened.ContainsValue(null) && (_current is null || _leftover.Any(x => x.Count(y => y is not null) > CheckReach));

    /// <summary>到最近一个样本为止，已经多少秒认不出位置</summary>
    internal double LostSeconds { get; private set; }

    /// <summary>认下一个样本，返回它是否有了位置</summary>
    internal bool Add(RecordSample sample)
    {
        _current ??= Open(maps[0]) ?? throw new InvalidOperationException($"地图 {maps[0]} 没能加载。");
        if (sample is { X: { } x, Y: { } y })
        {
            // 以前录的，或者图已经不在了，位置当时已经认好了
            if (Open(sample.Map ?? _current.Name) is not { } at)
            {
                // 那张地图没加载成，不能拿别的地图从这里接着认
                EndStretch();
                _current.Leave(true);
                return true;
            }

            _current = at;
            var known = new Point2f((float)x, (float)y);
            _current.MoveTo(known);
            Spread(_unknown, _unknown.Count, _current, known);
            EndStretch();
            return true;
        }

        if (sample.Scene != FrameScenes.World)
        {
            var isMoved = sample.Scene == FrameScenes.Loading;
            if (isMoved)
            {
                EndStretch();
            }

            _current.Leave(isMoved);
            return false;
        }

        if (!miniMaps.Contains(sample.MiniMapTime))
        {
            return false;
        }

        // 传送落地时画面还在淡入，右侧队伍没显示全。这时的小地图不拿整张地图去找，只跟着前后认
        _hasSeenSlot |= sample.Slot is not null;
        var isClear = sample.Slot is not null || !_hasSeenSlot;
        if (Read(sample, miniMap => _current.Locate(miniMap, sample.MiniMapTime, sample.T, isClear)) is { } position)
        {
            Found(sample, _current, position);
            Spread(_unknown, _unknown.Count, _current, position);
            EndStretch();
            return true;
        }

        _unknown.Add(sample);
        _lostSince ??= sample.T;
        LostSeconds = sample.T - _lostSince.Value;
        if (LostSeconds < OtherMapsAfter || sample.T < _nextOtherMaps || !isClear)
        {
            return false;
        }

        _nextOtherMaps = sample.T + Math.Clamp(LostSeconds, OtherMapsAfter, MaxOtherMapsInterval);
        if (TryOtherMaps(_unknown, _unknown.Count - 1) is not { } other)
        {
            return false;
        }

        _current = other;
        EndStretch();
        return true;
    }

    /// <summary>样本都给完了，把剩下的再认一遍。短暂经过能认的地方时，边录边认会错过</summary>
    internal void Complete()
    {
        EndStretch();
        foreach (var block in _leftover.Where(x => x.Count > CheckReach && x.All(y => y is not null)).OrderByDescending(x => x.Count).Take(MaxOtherMapsBlocks).ToList())
        {
            TryOtherMaps(block, block.Count / 2);
        }

        var places = SweepSteps
            .SelectMany(step => _leftover.SelectMany(block => GetSweeps(block.Count, step).Select(at => (Block: block, At: at))))
            .Distinct().ToList();
        for (var i = 0; i < places.Count && i < MaxSweeps; i++)
        {
            Remaining = Math.Min(places.Count, MaxSweeps) - i;
            Sweep(places[i].Block, places[i].At);
        }

        Remaining = 0;
    }

    /// <summary>短的一段至少试正中间一次</summary>
    private static IEnumerable<int> GetSweeps(int count, int step)
    {
        for (var i = Math.Min(step / 2, (count - 2) / 2); i >= 0 && i + 1 < count; i += step)
        {
            yield return i;
        }
    }

    private void Sweep(List<RecordSample?> block, int at)
    {
        if (block[at] is not { } sample || block[at + 1] is not { } next)
        {
            return;
        }

        foreach (var map in _used.Append(Open(maps[0])).OfType<GameLocator>().Distinct().ToList())
        {
            if (Search(sample, next, map) is { } position)
            {
                Found(next, map, position);
                block[at + 1] = null;
                Spread(block, at + 1, map, position);
                return;
            }
        }
    }

    /// <summary>拿整张地图认，后一张也对得上才算，返回后一张的位置</summary>
    private Point2f? Search(RecordSample sample, RecordSample next, GameLocator map) =>
        Read(sample, miniMap => Read(next, nextMap => map.LocateAnywhere(miniMap, sample.MiniMapTime, nextMap)));

    /// <summary>换别的地图认这一段，认出来了返回那张地图</summary>
    private GameLocator? TryOtherMaps(List<RecordSample?> block, int at)
    {
        if (at < 1 || block[at - 1] is not { } sample || block[at] is not { } next)
        {
            return null;
        }

        foreach (var map in maps.Where(x => x != _current!.Name).Select(Open).OfType<GameLocator>())
        {
            if (Search(sample, next, map) is not { } position)
            {
                continue;
            }

            // 站着不动时，认错也会一直认到同一处；走动起来前后都对得上才信
            var near = Trace(block, at, -1, map, position, CheckReach).Concat(Trace(block, at, 1, map, position, CheckReach)).ToList();
            if (near.Count < MinCheckHits || near.Max(x => x.Position.DistanceTo(position)) < MinCheckMove)
            {
                continue;
            }

            logger.LogInformation("自动录制：有一段是在地图 {Map} 上走的", map.Name);
            Found(next, map, position);
            block[at] = null;
            Spread(block, at, map, position);
            map.MoveTo(position);
            return map;
        }

        return null;
    }

    /// <summary>这一段到头了：前后都认过了，传送走了，或者录完了</summary>
    private void EndStretch()
    {
        if (_unknown.Any(x => x is not null))
        {
            _leftover.Add([.. _unknown]);
        }

        _unknown.Clear();
        _lostSince = null;
        _nextOtherMaps = 0;
        LostSeconds = 0;
    }

    /// <summary>从认出来的一处往前、往后，一张挨一张地认</summary>
    private void Spread(List<RecordSample?> block, int from, GameLocator map, Point2f position)
    {
        foreach (var step in new[] { -1, 1 })
        {
            foreach (var (at, found, confidence) in Trace(block, from, step, map, position, int.MaxValue))
            {
                Found(block[at]!, map, found, confidence);
                block[at] = null;
            }
        }
    }

    private List<(int At, Point2f Position, double? Confidence)> Trace(List<RecordSample?> block, int from, int step, GameLocator map, Point2f position, int reach)
    {
        var found = new List<(int, Point2f, double?)>();
        var misses = 0;
        for (var i = from + step; i >= 0 && i < block.Count && Math.Abs(i - from) <= reach && misses < MaxMisses && block[i] is { } sample; i += step)
        {
            if (Read(sample, miniMap => map.LocateNear(miniMap, position)) is { } next)
            {
                found.Add((i, next, map.Confidence));
                (position, misses) = (next, 0);
            }
            else
            {
                misses++;
            }
        }

        return found;
    }

    private void Found(RecordSample sample, GameLocator map, Point2f position) => Found(sample, map, position, map.Confidence);

    private void Found(RecordSample sample, GameLocator map, Point2f position, double? confidence)
    {
        _positions.Add(new RecordPosition(sample.T, Math.Round(position.X, 2), Math.Round(position.Y, 2), confidence is { } value ? Math.Round(value, 3) : null, map.Name));
        if (!_used.Contains(map))
        {
            _used.Add(map);
        }
    }

    /// <summary>加载不了的地图跳过，不再试</summary>
    private GameLocator? Open(string name)
    {
        if (!_opened.TryGetValue(name, out var map))
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                map = open(name);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "自动录制：地图 {Map} 没能加载", name);
            }

            _opened[name] = map;
        }

        return map;
    }

    /// <summary>一张出错不影响别的，当作没认出来</summary>
    private Point2f? Read(RecordSample sample, Func<Mat, Point2f?> locate)
    {
        cancellation.ThrowIfCancellationRequested();
        try
        {
            using var miniMap = miniMaps.Load(sample.MiniMapTime);
            return locate(miniMap);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogDebug(exception, "自动录制：有一张小地图没处理成");
            return null;
        }
    }

    public void Dispose()
    {
        foreach (var map in _opened.Values)
        {
            map?.Dispose();
        }
    }
}
