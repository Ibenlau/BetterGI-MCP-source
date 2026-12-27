using BetterGenshinImpact.GameTask.Actions;
using BetterGenshinImpact.GameTask.Observation;
using BetterGenshinImpact.Service.Control;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Control;

/// <summary>AI 和人轮流玩、边爬边做、打到一半进剧情：做过的事不能悄悄没了。帮助方法在 RecordingAiRunTests.cs</summary>
public sealed partial class RecordingTests
{
    /// <summary>在一小块地方来回走，每次都拐弯，简化不掉</summary>
    private void Wander(double x, int turns)
    {
        for (var i = 0; i < turns; i++)
        {
            _at = (x + i % 7 * 0.9, (i * 5 % 11 - 5) * 0.9);
            World();
        }
    }

    /// <summary>在墙边转悠很久：爬墙前后走准的那两段最多各 100 个点，超过的整个脚本都存不了</summary>
    [Fact]
    public void LongWanderAtWall_FitsTheLimit()
    {
        Walk(30, 0);
        Wander(33, 400);
        _at = (40, 0);
        World();
        Climb(12);
        _at = (41, 0);
        World();
        Wander(42, 400);
        Walk(90, 0);

        var script = Assert.Single(Build());

        var climb = Assert.Single(script.Steps, x => x.Kind == GameActionKinds.Climb);
        Assert.Equal((MapPoint.MaxCount, MapPoint.MaxCount), (climb.Approach!.Count, climb.Leave!.Count));
        Assert.Equal((40, 0), (climb.Approach[^1].X, climb.Approach[^1].Y));
        new AiScriptStore(_folder).Save(new ControlAiScript { Name = "转悠", Steps = script.Steps, Recording = script.Info }, new AiScriptFiles { Paths = script.Paths });
    }

    /// <summary>重爬时接在上一次走过来的那一段后面，加起来也不能超过</summary>
    [Fact]
    public void RepeatedClimb_FitsTheLimit()
    {
        Move(30, 0);
        Wander(33, 400);
        _at = (40, 0);
        World();
        Climb(12, 270);
        Hold(4);
        Move(34, 0);
        Move(40, 0);
        Climb(16, 270);
        Move(70, 0);

        var climb = Assert.Single(Assert.Single(Build()).Steps, x => x.Kind == GameActionKinds.Climb);

        Assert.Equal(MapPoint.MaxCount, climb.Approach!.Count);
        Assert.Equal((40, 0), (climb.Approach[^1].X, climb.Approach[^1].Y));
    }

    /// <summary>人先玩，再交给 AI，或 AI 停了很久、人接手：人按的交互键照样写</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HumanTurn_IsNotTakenForAi(bool isAfterAi)
    {
        Walk(30, 0);
        if (isAfterAi)
        {
            Act(GameActionKinds.LookAround);
            Stay(20);
        }

        Walk(50, 0);
        Stay(3, "石碑");
        Stay(20);
        Walk(70, 0);
        Stay(isAfterAi ? 5 : 2);
        Act(GameActionKinds.Look);
        Move(100, 0);

        Assert.Equal(["石碑"], Prompts(Assert.Single(Build())));
    }

    /// <summary>贴着墙、挂在墙上时放的技能，不管认不认得出位置，都写在爬墙前面</summary>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 6)]
    [InlineData(false, 0)]
    [InlineData(false, 6)]
    public void SkillOnTheWall_IsKept(bool isLocated, int after)
    {
        Move(40, 0);
        Climb(after, 270, isLocated);
        _time += 0.7; // 推算的按下时刻正好是下一个样本
        Act(new GameAction { Kind = GameActionKinds.Cast, Skill = "skill" });
        _time -= 0.7;
        Climb(16, 270, isLocated);
        _at = (41, 0);
        World();
        Move(70, 0);

        var script = Assert.Single(Build());

        Assert.Equal(["path", "look", "switch_character", "cast", "climb", "path"], Kinds(script));
    }

    /// <summary>打到一半进了剧情，是前后两场；放大招时画面认不出一两秒、看了一眼地图，还是一场，前后都很短也算打过</summary>
    [Theory]
    [InlineData(FrameScenes.Dialog, 4, 2)]
    [InlineData(FrameScenes.Unknown, 2, 1)]
    [InlineData(FrameScenes.Map, 2, 1)]
    public void Fight_IsSplitOnlyByOtherScenes(string scene, double seconds, int expected)
    {
        Walk(30, 0);
        Stay(seconds / 2, enemies: 3);
        Stay(seconds / 2, enemies: 2);
        Scene(scene, 1.5);
        for (var i = 0; i < seconds * 4; i++)
        {
            _at = (30 + i % 2 * 3, i % 3 * 2); // 打的时候会挪动，不是在走路
            World(enemies: i < seconds * 2 ? 2 : 1);
        }

        _at = (30, 0);
        Stay(1);
        Walk(60, 0);

        var script = Assert.Single(Build());

        var fights = script.Steps.Where(x => x.Kind == GameActionKinds.Path).SelectMany(x => Positions(script, x)).ToList();
        Assert.Equal(expected, fights.Count(x => (string?)x["action"] == "fight"));
        Assert.All(fights, x => Assert.InRange((double)x["y"]!, 0, expected == 1 ? 1 : 4));
    }

    /// <summary>站在受伤的同伴旁边看了一眼地图，回来就走开：血条一直没变，不是在打</summary>
    [Fact]
    public void BystanderBar_AroundMap_IsNotAFight()
    {
        Walk(30, 0);
        Stay(5, enemies: 1);
        Scene(FrameScenes.Map, 1.5);
        World(enemies: 1);
        _at = (33, 0);
        Walk(60, 0);

        Assert.False(HasFight(Assert.Single(Build())));
    }

    /// <summary>打着打着很快传送到别处接着打：两处都要写</summary>
    [Fact]
    public void FightsAtBothEndsOfTeleport_AreKept()
    {
        Walk(30, 0);
        Stay(4, enemies: 2);
        Stay(4, enemies: 1);
        Scene(FrameScenes.Map, 2);
        _at = (1000, 1000);
        Stay(4, enemies: 2);
        Stay(4, enemies: 1);
        Walk(1030, 1000);

        Assert.Equal(2, Assert.Single(Build()).Paths.Values.Count(x => x.Contains("\"fight\"")));
    }

    /// <summary>第一眼就在打、马上打完的，也写进去</summary>
    [Fact]
    public void FightAtFirstFrame_IsKept()
    {
        World(enemies: 1);
        Act(new GameAction { Kind = GameActionKinds.Fight, Seconds = 5 });
        _events[^1] = _events[^1] with { T = 0.1 };
        Move(30, 0);

        var script = Assert.Single(Build());

        Assert.Contains(Positions(script, script.Steps[0]), x => (string?)x["action"] == "fight");
    }

    /// <summary>爬到顶时已经开打：爬墙那一步跳过了开头，这一场不能跟着没了</summary>
    [Fact]
    public void FightStartedAtTheTop_IsKept()
    {
        Walk(40, 0);
        Climb(8);
        World(enemies: 2); // 翻上去的那一下
        Climb(1);
        Stay(4, enemies: 2);
        Stay(3, enemies: 1);
        Stay(1);
        Walk(60, 0);

        var script = Assert.Single(Build());

        Assert.Equal(["path", "climb", "path"], Kinds(script));
        Assert.True(HasFight(script));
    }
}
