using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Recording;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>从存好的小地图认位置：认得多慢都不能少，认不出的不编</summary>
public sealed class SampleLocatorTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"BetterGI.UnitTest.{Guid.NewGuid():N}");
    private readonly FakeMap _map = new();
    private readonly MiniMapStore _miniMaps;
    private readonly List<RecordSample> _samples = [];
    private readonly Dictionary<double, RecordPosition> _found = [];
    private readonly Dictionary<double, double> _walked = [];
    private double _time;
    private double _x = 1000;
    private int? _slot = 1;

    public SampleLocatorTests()
    {
        _miniMaps = new MiniMapStore(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    /// <summary>边走边录，每次样本走 2</summary>
    private List<double> Walk(int count, MiniMapView view = MiniMapView.Clear, int map = 0, double step = 2)
    {
        for (var i = 0; i < count; i++)
        {
            _x += step;
            using var miniMap = FakeMap.Draw(_x, view, map);
            _miniMaps.Save(_time, miniMap);
            _walked[_time] = _x;
            Add(FrameScenes.World);
        }

        return _walked.Keys.TakeLast(count).ToList();
    }

    private void Teleport(double x)
    {
        for (var i = 0; i < 8; i++)
        {
            Add(FrameScenes.Loading);
        }

        _x = x;
    }

    private void Add(string scene)
    {
        _samples.Add(new RecordSample { T = _time, Scene = scene, Slot = scene == FrameScenes.World ? _slot : null });
        _time = Math.Round(_time + 0.25, 2);
    }

    /// <summary>录完了才开始认，相当于电脑慢到一张都没来得及认</summary>
    private void LocateAll(params (string Name, FakeMap Map)[] others)
    {
        var maps = others.Prepend((Name: "Teyvat", Map: _map)).ToDictionary(x => x.Name, x => x.Map);
        using var locator = new SampleLocator([.. maps.Keys], name => new GameLocator(name, maps[name], (_, _) => true), _miniMaps, NullLogger.Instance);
        _samples.ForEach(x => locator.Add(x));
        locator.Complete();
        Assert.Equal(locator.Positions.Count, locator.Positions.Select(x => x.T).Distinct().Count());
        foreach (var position in locator.Positions)
        {
            Assert.Equal(_walked[position.T], position.X);
            _found[position.T] = position;
        }
    }

    private void AssertFoundExcept(IEnumerable<double> hidden) => Assert.Equal(_walked.Keys.Except(hidden).Order(), _found.Keys.Order());

    [Fact]
    public void LongBacklog_LosesNothing()
    {
        Walk(300);
        Teleport(9000);
        Walk(300);

        LocateAll();

        AssertFoundExcept([]);
        Assert.True(_map.GlobalMatches <= 4, $"整图匹配了 {_map.GlobalMatches} 次");
    }

    /// <summary>落地后画面还在淡入，整张地图认不出，走远了才认出来：回头把刚落地的那段补上</summary>
    [Fact]
    public void UnclearStart_IsFilledBackwards()
    {
        Walk(20);
        Teleport(9000);
        Walk(60, MiniMapView.Unclear);
        Walk(40);

        LocateAll();

        AssertFoundExcept([]);
    }

    /// <summary>落地没认出来，没等到下一次整图匹配就又传送走了</summary>
    [Fact]
    public void ShortStretch_IsNotSkipped()
    {
        Walk(4, MiniMapView.Unclear);
        Walk(10);
        Teleport(9000);
        Walk(4, MiniMapView.Unclear);
        Walk(10);

        LocateAll();

        AssertFoundExcept([]);
    }

    /// <summary>跟丢以后走出很远又认出来：两头分别接上</summary>
    [Fact]
    public void LostMidway_IsFilledFromBothEnds()
    {
        Walk(20);
        var hidden = Walk(8, MiniMapView.Hidden);
        _x += 120; // 一直往前滑，回来时已经超出上一处的范围
        Walk(60, MiniMapView.Unclear);
        Walk(30);

        LocateAll();

        AssertFoundExcept(hidden);
    }

    /// <summary>待在认不出的地方，中间只露面两三秒：不管正好落在哪一刻，录完都能补上</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(15)]
    [InlineData(22)]
    public void BriefView_IsFoundAfterwards(int offset)
    {
        Walk(20);
        Teleport(3000);
        var hidden = Walk(80 + offset, MiniMapView.Hidden);
        Walk(8);
        hidden.AddRange(Walk(60, MiniMapView.Hidden));

        LocateAll();

        AssertFoundExcept(hidden);
    }

    /// <summary>队伍栏一时看不清时，小地图也留着，跟着前后认出来</summary>
    [Fact]
    public void HiddenParty_StillHasPositions()
    {
        Walk(20);
        _slot = null;
        Walk(20);
        _slot = 1;
        Walk(20);
        Teleport(9000);
        _slot = null;
        Walk(6); // 刚落地，只能等看清了再往回补
        _slot = 1;
        Walk(20);

        LocateAll();

        AssertFoundExcept([]);
    }

    /// <summary>确实认不出的不编一个位置，图全都留着</summary>
    [Fact]
    public void Unrecognizable_IsKeptNotGuessed()
    {
        Walk(20);
        var hidden = Walk(6, MiniMapView.Hidden);
        Walk(20);

        LocateAll();

        AssertFoundExcept(hidden);
        Assert.Equal(46, Directory.GetFiles(_folder).Length);
    }

    /// <summary>去了别的地图再回来，每一段都记着在哪张地图</summary>
    [Fact]
    public void OtherMap_IsRecognized()
    {
        Walk(40);
        Teleport(5000);
        var away = Walk(100, map: 2);
        Teleport(2000);
        Walk(100);

        LocateAll(("TheChasm", new FakeMap(1)), ("Enkanomiya", new FakeMap(2)));

        AssertFoundExcept([]);
        Assert.All(_found.Values, x => Assert.Equal(away.Contains(x.T) ? "Enkanomiya" : "Teyvat", x.Map));
    }

    /// <summary>在屋里认不出时，别的地图每次都认到同一处，人却在走：那是认错</summary>
    [Fact]
    public void OtherMap_IsNotTrustedWhenItNeverMoves()
    {
        Walk(40);
        var hidden = Walk(200, MiniMapView.Hidden);
        Walk(40);

        LocateAll(("TheChasm", new FakeMap { Misread = new Point2f(700, 500) }));

        AssertFoundExcept(hidden);
    }

    /// <summary>站在认不出的地方不动，一直是同一张图：整张地图只找一次，不能每个样本都找。走开以后照样认</summary>
    [Fact]
    public void StandingStill_IsSearchedOnce()
    {
        Teleport(3000);
        using (var hidden = FakeMap.Draw(3000, MiniMapView.Hidden))
        {
            _miniMaps.Save(_time, hidden);
        }

        for (var (i, first) = (0, _time); i < 400; i++)
        {
            Add(FrameScenes.World);
            _samples[^1] = _samples[^1] with { MiniMap = i == 0 ? null : first };
        }

        Walk(20);

        LocateAll();

        AssertFoundExcept([]);
        Assert.True(_map.GlobalMatches <= 4, $"整图匹配了 {_map.GlobalMatches} 次");
    }

    /// <summary>有一张地图加载不了，不影响别的</summary>
    [Fact]
    public void BrokenMap_IsSkipped()
    {
        Walk(100, map: 2);
        var maps = new Dictionary<string, FakeMap> { ["Teyvat"] = _map, ["Enkanomiya"] = new(2) };
        using var locator = new SampleLocator(["Teyvat", "TheChasm", "Enkanomiya"], name => new GameLocator(name, maps[name], (_, _) => true), _miniMaps, NullLogger.Instance);

        _samples.ForEach(x => locator.Add(x));
        locator.Complete();

        Assert.Equal(100, locator.Positions.Count);
    }

    /// <summary>以前录的，位置写在样本里、图已经删了：接着已有的位置补剩下的</summary>
    [Fact]
    public void OldRecording_ContinuesFromKnownPositions()
    {
        Walk(60, MiniMapView.Unclear);
        for (var i = 0; i < 30; i++)
        {
            _samples[i] = _samples[i] with { X = _walked[_samples[i].T], Y = 500, Map = "Teyvat" };
        }

        LocateAll();

        Assert.Equal(_walked.Keys.Skip(30), _found.Keys.Order());
    }

    /// <summary>已有的位置在没加载成的地图上，不拿别的地图从那里接着认</summary>
    [Fact]
    public void KnownPositionOnMissingMap_IsNotContinuedElsewhere()
    {
        Walk(60, MiniMapView.Unclear);
        for (var i = 20; i < 40; i++)
        {
            _samples[i] = _samples[i] with { X = _walked[_samples[i].T], Y = 500, Map = "TheChasm" };
        }

        LocateAll();

        Assert.Empty(_found);
    }

    /// <summary>磁盘不够时先放在内存里，照样能认；腾出空间后写进去</summary>
    [Fact]
    public void DiskFull_KeepsMiniMapUntilThereIsRoom()
    {
        var free = 0L;
        var miniMaps = new MiniMapStore(_folder, () => free);
        using var miniMap = FakeMap.Draw(1234, MiniMapView.Clear);

        miniMaps.Save(1, miniMap);
        Assert.NotNull(miniMaps.Problem);
        Assert.True(miniMaps.Contains(1));
        Assert.True(miniMaps.UnsavedBytes > 0);
        Assert.False(Directory.Exists(_folder));

        free = long.MaxValue;
        Assert.True(miniMaps.Flush());
        Assert.Null(miniMaps.Problem);
        Assert.Equal(0, miniMaps.UnsavedBytes);
        using var loaded = new MiniMapStore(_folder).Load(1);
        Assert.Equal(1234, _map.GetMiniMapPosition(loaded).X);
    }

    /// <summary>以前录的存成 PNG，照样能读、能重新认</summary>
    [Fact]
    public void OldPng_IsStillReadable()
    {
        using var miniMap = FakeMap.Draw(1234, MiniMapView.Clear);
        Directory.CreateDirectory(_folder);
        Cv2.ImEncode(".png", miniMap, out var png);
        File.WriteAllBytes(Path.Combine(_folder, "00012.25.png"), png);

        Assert.True(_miniMaps.Contains(12.25));
        Assert.False(_miniMaps.Contains(12.5));
        using var loaded = _miniMaps.Load(12.25);
        Assert.Equal(1234, _map.GetMiniMapPosition(loaded).X);
    }

    /// <summary>文件夹建不了也一样，不丢</summary>
    [Fact]
    public void DiskFailure_KeepsMiniMapInMemory()
    {
        File.WriteAllText(_folder, "同名文件占着，建不了文件夹");
        try
        {
            using var miniMap = FakeMap.Draw(1234, MiniMapView.Clear);
            _miniMaps.Save(1, miniMap);
            Assert.NotNull(_miniMaps.Problem);
            using var loaded = _miniMaps.Load(1);
            Assert.Equal(1234, _map.GetMiniMapPosition(loaded).X);
        }
        finally
        {
            File.Delete(_folder);
        }

        Assert.True(_miniMaps.Flush());
        Assert.True(File.Exists(Assert.Single(Directory.GetFiles(_folder))));
    }
}
