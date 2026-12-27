using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.GameTask.Recording;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>实机踩过的坑的边界：旁观血条、滑过 NPC、爬墙、连续传送、空的和极短的录制</summary>
public sealed partial class RecordingTests
{
    private void Climb(int samples, double? yaw = 90, bool located = true, int enemies = 0)
    {
        for (var i = 0; i < samples; i++)
        {
            World(motion: FrameMotions.Climb, yaw: yaw, located: located, enemies: enemies);
        }
    }

    private void Travel(double x, double y)
    {
        Scene(FrameScenes.Map, 2);
        Scene(FrameScenes.Loading, 2);
        _at = (x, y);
    }

    private static List<string> Kinds(RecordedScript script) => script.Steps.Select(x => x.Kind).ToList();

    private static bool HasFight(RecordedScript script) => script.Paths.Values.Any(x => x.Contains("\"fight\""));

    /// <summary>站在受伤的同伴旁边，血条还在就进了剧情：没有打</summary>
    [Fact]
    public void BystanderBar_BeforeDialog_IsNotAFight()
    {
        Walk(30, 0);
        Stay(5, "受伤的士兵", enemies: 1);
        Scene(FrameScenes.Dialog, 3);
        Stay(1);

        var script = Assert.Single(Build());

        Assert.False(HasFight(script));
        Assert.Equal(["path", "wait_for", "interact", "wait_for", "talk"], Kinds(script));
    }

    /// <summary>站着没动也算打过：血条少了，或者在原地就打没了</summary>
    [Theory]
    [InlineData(2, 1)]
    [InlineData(1, 1)]
    public void StandingFight_IsStillAFight(int first, int then)
    {
        Walk(30, 0);
        Stay(3, enemies: first);
        Stay(3, enemies: then);
        Stay(2);
        Walk(60, 0);

        Assert.True(HasFight(Assert.Single(Build())));
    }

    /// <summary>从 NPC 身边滑过去，紧接着开地图传送走：没有交互</summary>
    [Fact]
    public void PassingPromptThenTeleport_IsNotAnInteraction()
    {
        Walk(30, 0);
        for (var i = 0; i < 3; i++)
        {
            _at = (_at.X + 1.5, 0);
            World("米哈伊尔");
        }

        Travel(1000, 1000);
        Walk(1030, 1000);

        Assert.Equal(["path", "path"], Kinds(Assert.Single(Build())));
    }

    /// <summary>没读到朝向要交接时，路线照样走到墙根，不能停在 10 以外</summary>
    [Fact]
    public void ClimbWithoutYaw_StillWalksToTheWall()
    {
        Walk(40, 0);
        Climb(6, yaw: null);
        Walk(40, 20);

        var script = Assert.Single(Build());

        Assert.Equal(["path", "handoff", "path"], Kinds(script));
        Assert.Equal((40, 0), Last(Positions(script, script.Steps[0])));
    }

    /// <summary>爬墙时小地图认不出：爬墙这一步不能悄悄没了，否则回放会直直走向墙里</summary>
    [Theory]
    [InlineData(8)]
    [InlineData(40)]
    public void ClimbWithoutPosition_IsKept(int samples)
    {
        Walk(40, 0);
        Climb(samples, located: false);
        Walk(41.5, 0);
        Walk(70, 0);

        var script = Assert.Single(Build());

        var climb = Assert.Single(script.Steps, x => x.Kind == GameActionKinds.Climb);
        Assert.InRange(climb.Top!.X, 40, 41.5);
        Assert.Equal((40, 0), (climb.Approach![^1].X, climb.Approach[^1].Y));
    }

    /// <summary>爬墙前后都没有位置，写不出这一步，要交接</summary>
    [Fact]
    public void ClimbWithoutAnyPosition_IsHandedOff()
    {
        Climb(8, located: false);
        Stay(1, located: false);

        Assert.Equal(["handoff"], Kinds(Assert.Single(Build())));
    }

    /// <summary>爬的时候就看得到上面敌人的血条：爬墙和爬上去以后的战斗都要留着</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(20)]
    public void FightAboveWall_KeepsBothClimbAndFight(int enemiesFrom)
    {
        Walk(40, 0);
        World(enemies: enemiesFrom == 0 ? 1 : 0);
        Climb(enemiesFrom);
        Climb(24 - enemiesFrom, enemies: 1);
        Walk(43, 0);
        Stay(3, enemies: 2);
        Stay(3, enemies: 1);
        Stay(1);
        Walk(60, 0);

        var script = Assert.Single(Build());

        Assert.Equal(["path", "climb", "path"], Kinds(script));
        Assert.Contains(Positions(script, script.Steps[2]), x => (string?)x["action"] == "fight");
        Assert.DoesNotContain(Positions(script, script.Steps[0]), x => (string?)x["action"] == "fight");
    }

    /// <summary>落地后画面还在淡入，闪了一下认不出的界面：照样认得出去了哪个传送点</summary>
    [Fact]
    public void Landing_SurvivesFlicker()
    {
        Walk(30, 0);
        Travel(1000, 1000);
        Stay(0.5, located: false);
        Scene(FrameScenes.Unknown, 0.25);
        Stay(1);
        Walk(1030, 1000);

        var script = Assert.Single(Build());

        Assert.Equal(["path", "path"], Kinds(script));
        Assert.Equal("teleport", (string?)Positions(script, script.Steps[1])[0]["type"]);
    }

    /// <summary>连着传送两次，中间那次刚落地就走，没认出在哪：最后去的地方认得出就不用人接手</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TeleportTwice_OnlyNeedsTheLastLanding(bool isMisread)
    {
        Walk(30, 0);
        Travel(4000, -3000);
        Stay(0.5, located: isMisread); // 认错的一两个位置会被去掉
        Stay(1.5, located: false);
        Travel(1000, 1000);
        Walk(1030, 1000);

        var script = Assert.Single(Build());

        Assert.Equal(["path", "path"], Kinds(script));
        Assert.Equal((1000, 1000), ((double)Positions(script, script.Steps[1])[0]["x"]!, (double)Positions(script, script.Steps[1])[0]["y"]!));
    }

    /// <summary>最后一次也没认出来，仍然要交接，但只交接一次</summary>
    [Fact]
    public void UnknownLanding_IsHandedOffOnce()
    {
        Walk(30, 0);
        Travel(4000, -3000);
        Stay(2, located: false);
        Travel(5000, -3000);
        Walk(5030, -3000);

        Assert.Equal(["path", "handoff", "path"], Kinds(Assert.Single(Build())));
    }

    [Fact]
    public void EmptyRecording_ProducesNothing() => Assert.Empty(Build());

    /// <summary>刚点开始就点结束：不出错，也不编出步骤</summary>
    [Theory]
    [InlineData(FrameScenes.World, true)]
    [InlineData(FrameScenes.World, false)]
    [InlineData(FrameScenes.Map, false)]
    [InlineData(FrameScenes.Loading, false)]
    [InlineData(FrameScenes.Unknown, false)]
    public void SingleSample_ProducesNothing(string scene, bool located)
    {
        Add(new RecordSample { Scene = scene, X = located ? 0 : null, Y = located ? 0 : null });
        Assert.Empty(Build());
    }

    /// <summary>一个样本都没有、只做了标记：标记的话不能丢</summary>
    [Fact]
    public void OnlyMark_IsKept()
    {
        _events.Add(new RecordEvent { T = 0.1, Kind = RecordEvent.Mark, Message = "这里要解谜" });
        Assert.Equal("这里要解谜", Assert.Single(Assert.Single(Build()).Steps).Message);
    }

    /// <summary>只走了两三步也能回放</summary>
    [Fact]
    public void ShortWalk_IsReplayable()
    {
        World();
        Walk(3, 0);

        var script = Assert.Single(Build());

        Assert.Equal(["path"], Kinds(script));
        Assert.Equal((3, 0), Last(Positions(script, script.Steps[0])));
        Assert.Null(script.Info.Warnings);
    }

    /// <summary>从第几个样本起是在另一张地图上</summary>
    private void SetMaps(int arrival, string map)
    {
        for (var i = 0; i < _samples.Count; i++)
        {
            _samples[i] = _samples[i] with { Map = _samples[i].X is null ? null : i < arrival ? "Teyvat" : map };
        }
    }

    private static List<string?> Maps(RecordedScript script) =>
        script.Steps.Where(x => x.Kind == GameActionKinds.Path).Select(x => (string?)JObject.Parse(script.Paths[x.File!])["info"]!["map_name"]).ToList();

    /// <summary>两张地图的点挨在一起：中间没有路可补，不能一直补下去把内存吃光</summary>
    [Fact]
    public void RouteCleaner_AddsNothingBetweenMaps()
    {
        List<TrackPoint> track = [new(0, 0, null, "Teyvat"), new(10, 0, null, "Teyvat"), new(500, 0, null, "Enkanomiya"), new(510, 0, null, "Enkanomiya")];

        var route = RouteCleaner.Clean(track);

        Assert.All(track, x => Assert.Contains(x, route));
        Assert.All(route, x => Assert.InRange(x.X, x.Map == "Teyvat" ? 0 : 500, x.Map == "Teyvat" ? 10 : 510));
        Assert.Equal(route.OrderBy(x => x.X), route);
    }

    /// <summary>只看到一个界面，关掉后已经在很远的地方，或另一张地图上：前后不能连成一条路线</summary>
    [Theory]
    [InlineData("Teyvat", 500)]
    [InlineData("Enkanomiya", 30)]
    public void MovedBehindMenu_IsNotOneRoute(string map, double x)
    {
        Walk(30, 0);
        Scene(FrameScenes.Menu, 3);
        var arrival = _samples.Count;
        _at = (x, 0);
        Walk(x + 30, 0);
        SetMaps(arrival, map);

        var script = Assert.Single(Build());

        Assert.Equal(["path", "handoff", "path"], Kinds(script));
        Assert.Equal(["Teyvat", map], Maps(script));
        Assert.Equal((30, 0), Last(Positions(script, script.Steps[0])));
    }

    /// <summary>刚换到另一张地图就在打怪，开打时认没认出位置都一样：打怪的地方不接在前一张地图的路线后面</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FightRightAfterOtherMap_IsNotOneRoute(bool isLocatedAtStart)
    {
        Walk(30, 0);
        var arrival = _samples.Count;
        Stay(1, enemies: 2, located: isLocatedAtStart);
        Stay(4, enemies: 2);
        Stay(1, enemies: 1);
        Walk(60, 0);
        SetMaps(arrival, "Enkanomiya");

        var script = Assert.Single(Build());

        Assert.Equal(["path", "handoff", "path"], Kinds(script));
        Assert.Equal(["Teyvat", "Enkanomiya"], Maps(script));
        Assert.Single(script.Paths.Values, x => x.Contains("\"fight\""));
    }

    /// <summary>还没看到第一帧 AI 就动了手：不知道当时是什么画面，不出错，也不算在后面的界面里</summary>
    [Theory]
    [InlineData(FrameScenes.Menu)]
    [InlineData(FrameScenes.Unknown)]
    [InlineData(FrameScenes.Map)]
    public void ActionsBeforeFirstFrame_AreIgnored(string scene)
    {
        foreach (var action in new[]
                 {
                     new GameAction { Kind = GameActionKinds.ClickUi, X = 500, Y = 500 }, new GameAction { Kind = GameActionKinds.Back },
                     new GameAction { Kind = GameActionKinds.Interact }, new GameAction { Kind = GameActionKinds.Cast, Skill = "skill" }
                 })
        {
            _time += 0.5;
            Act(action);
        }

        _time += 0.5;
        Scene(scene, 3);
        Move(30, 0);

        Assert.Equal(["path"], Kinds(Assert.Single(Build())));
    }
}
